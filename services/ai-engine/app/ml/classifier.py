import csv
import hashlib
import json
import re
import threading
from collections.abc import Collection
from datetime import datetime, timezone
from pathlib import Path

import joblib
import numpy as np
from sklearn.calibration import CalibratedClassifierCV
from sklearn.feature_extraction.text import TfidfVectorizer
from sklearn.metrics import accuracy_score, confusion_matrix, f1_score, precision_recall_fscore_support
from sklearn.model_selection import StratifiedKFold, cross_val_predict
from sklearn.pipeline import Pipeline
from sklearn.svm import LinearSVC

from app.ml.folding import fold_text
from app.ml.normalizer import normalize_text
from app.schemas import (
    ActiveLearningSampleResult,
    ClassMetric,
    ClassificationResult,
    DocumentCategory,
    ExplainabilityInfo,
    ModelMetrics,
    ModelVersionSummary,
    TrainableCategory,
)

LABELS: list[str] = ["IdCard", "Document", "Form", "Invoice"]
_VERSION_MODEL_RE = re.compile(r"^model_v(\d+)\.joblib$")
_KV_LINE_RE = re.compile(r"^\s*[^:\n]{2,40}:\s+\S+")


def _content_hash(normalized_text: str) -> str:
    return hashlib.sha256(normalized_text.encode("utf-8")).hexdigest()


# Photographed cards often yield only a few unreadable words. That there are so few is a clue in itself.
_SHORT_TEXT_WORDS = 6
_SHORT_TEXT_TOKEN = "shorttextmark"


def _prepare_for_model(normalized_text: str) -> str:
    """Folded, so that an example in Cyrillic also teaches the same words in Latin, with or without diacritics."""
    text = fold_text(normalized_text)
    return f"{text} {_SHORT_TEXT_TOKEN}" if len(text.split()) < _SHORT_TEXT_WORDS else text


def _new_vectorizer() -> TfidfVectorizer:
    return TfidfVectorizer(ngram_range=(1, 2), sublinear_tf=True, max_features=12000, preprocessor=_prepare_for_model)


class DocumentClassifier:
    """Local CPU multimodal document classifier with active learning and versioned persistence."""

    def __init__(
        self,
        seed_csv_path: Path,
        models_dir: Path,
        active_learning_path: Path,
        auto_retrain_every: int = 5,
    ) -> None:
        self.seed_csv_path = Path(seed_csv_path)
        self.models_dir = Path(models_dir)
        self.active_learning_path = Path(active_learning_path)
        self.auto_retrain_every = auto_retrain_every
        self._lock = threading.RLock()

        self._seed_samples: list[tuple[str, str]] = []
        self._active_samples: list[dict] = []
        self._known_hashes: set[str] = set()

        self._vectorizer: TfidfVectorizer | None = None
        self._classifier: CalibratedClassifierCV | None = None
        self._metrics: ModelMetrics | None = None

        self._load_datasets()

    def _load_datasets(self) -> None:
        seed_samples: list[tuple[str, str]] = []
        known_hashes: set[str] = set()

        with self.seed_csv_path.open("r", encoding="utf-8", newline="") as f:
            reader = csv.DictReader(f)
            for row in reader:
                category = (row.get("category") or "").strip()
                if category not in LABELS:
                    continue
                norm = normalize_text(row.get("text") or "")
                if not norm:
                    continue
                seed_samples.append((norm, category))
                known_hashes.add(_content_hash(norm))

        active_samples: list[dict] = []
        if self.active_learning_path.exists():
            with self.active_learning_path.open("r", encoding="utf-8") as f:
                for line in f:
                    line = line.strip()
                    if not line:
                        continue
                    record = json.loads(line)
                    norm = record.get("normalized_text") or normalize_text(record.get("text") or "")
                    category = record.get("category")
                    if not norm or category not in LABELS:
                        continue
                    h = record.get("content_hash") or _content_hash(norm)
                    record["normalized_text"] = norm
                    record["content_hash"] = h
                    active_samples.append(record)
                    known_hashes.add(h)

        self._seed_samples = seed_samples
        self._active_samples = active_samples
        self._known_hashes = known_hashes

    def _find_latest_version(self) -> int | None:
        if not self.models_dir.exists():
            return None
        versions: list[int] = []
        for path in self.models_dir.iterdir():
            match = _VERSION_MODEL_RE.match(path.name)
            if match:
                ver = int(match.group(1))
                if (self.models_dir / f"metrics_v{ver}.json").exists():
                    versions.append(ver)
        return max(versions) if versions else None

    def _load_history_from_disk(self) -> list[ModelVersionSummary]:
        if not self.models_dir.exists():
            return []
        latest = self._find_latest_version()
        if latest is None:
            return []
        metrics_data = json.loads((self.models_dir / f"metrics_v{latest}.json").read_text(encoding="utf-8"))
        return [ModelVersionSummary.model_validate(item) for item in metrics_data.get("history", [])]

    def get_metrics(self) -> ModelMetrics:
        """Return currently loaded metrics, loading or training v1 if needed."""
        with self._lock:
            if self._metrics is not None:
                return self._metrics
            return self.load_or_train()

    def load_or_train(self) -> ModelMetrics:
        """
        Load the latest persisted model version from models_dir, or train one if there is none or it was made for other
        categories. What people confirmed is kept apart from the model, so it survives that.
        """
        with self._lock:
            latest = self._find_latest_version()
            if latest is not None:
                metrics_path = self.models_dir / f"metrics_v{latest}.json"
                metrics = ModelMetrics.model_validate_json(metrics_path.read_text(encoding="utf-8"))
                if metrics.labels != LABELS:
                    return self.train_and_evaluate()
                bundle = joblib.load(self.models_dir / f"model_v{latest}.joblib")
                self._vectorizer = bundle["vectorizer"]
                self._classifier = bundle["classifier"]
                self._metrics = metrics
                return metrics
            return self.train_and_evaluate()

    def train_and_evaluate(self) -> ModelMetrics:
        """Run 5-fold stratified CV evaluation, fit calibrated full model, and persist new version."""
        with self._lock:
            texts = [t for t, _ in self._seed_samples] + [r["normalized_text"] for r in self._active_samples]
            y = [c for _, c in self._seed_samples] + [r["category"] for r in self._active_samples]

            cv = StratifiedKFold(n_splits=5, shuffle=True, random_state=42)
            eval_pipeline = Pipeline(
                [
                    ("tfidf", _new_vectorizer()),
                    ("clf", LinearSVC(class_weight="balanced", C=1.0, random_state=42)),
                ]
            )
            y_pred = cross_val_predict(eval_pipeline, texts, y, cv=cv)

            accuracy = float(accuracy_score(y, y_pred))
            macro_f1 = float(f1_score(y, y_pred, labels=LABELS, average="macro", zero_division=0))
            precisions, recalls, f1s, supports = precision_recall_fscore_support(
                y, y_pred, labels=LABELS, average=None, zero_division=0
            )
            cm = confusion_matrix(y, y_pred, labels=LABELS).tolist()

            per_class: dict[str, ClassMetric] = {}
            for idx, label in enumerate(LABELS):
                per_class[label] = ClassMetric(
                    precision=float(precisions[idx]),
                    recall=float(recalls[idx]),
                    f1=float(f1s[idx]),
                    support=int(supports[idx]),
                )

            class_counts = {label: int(sum(1 for label_y in y if label_y == label)) for label in LABELS}

            vectorizer = _new_vectorizer()
            X_all = vectorizer.fit_transform(texts)
            calibrated_clf = CalibratedClassifierCV(
                LinearSVC(class_weight="balanced", C=1.0, random_state=42),
                cv=5,
            )
            calibrated_clf.fit(X_all, y)

            latest = self._find_latest_version()
            next_version_num = (latest + 1) if latest is not None else 1
            version_str = f"v{next_version_num}"
            trained_at = datetime.now(timezone.utc).isoformat()

            prior_history = self._load_history_from_disk()
            summary = ModelVersionSummary(
                model_version=version_str,
                total_samples=len(texts),
                accuracy=accuracy,
                macro_f1=macro_f1,
                trained_at_utc=trained_at,
            )
            history = [*prior_history, summary]

            metrics = ModelMetrics(
                model_version=version_str,
                total_samples=len(texts),
                seed_samples=len(self._seed_samples),
                active_learning_samples=len(self._active_samples),
                class_counts=class_counts,
                accuracy=accuracy,
                macro_f1=macro_f1,
                labels=list(LABELS),
                per_class=per_class,
                confusion_matrix=cm,
                trained_at_utc=trained_at,
                history=history,
            )

            self.models_dir.mkdir(parents=True, exist_ok=True)
            joblib.dump({"vectorizer": vectorizer, "classifier": calibrated_clf}, self.models_dir / f"model_{version_str}.joblib")
            (self.models_dir / f"metrics_{version_str}.json").write_text(
                metrics.model_dump_json(indent=2),
                encoding="utf-8",
            )

            self._vectorizer = vectorizer
            self._classifier = calibrated_clf
            self._metrics = metrics
            return metrics

    def _predict_base_probabilities(self, normalized_text: str) -> dict[str, float]:
        if self._vectorizer is None or self._classifier is None:
            self.load_or_train()
        assert self._vectorizer is not None and self._classifier is not None
        X = self._vectorizer.transform([normalized_text])
        probs = self._classifier.predict_proba(X)[0]
        classes = list(self._classifier.classes_)
        return {label: float(probs[classes.index(label)]) for label in LABELS}

    def _extract_top_tokens(self, normalized_text: str, target_category: str, limit: int = 5) -> list[str]:
        if self._vectorizer is None or self._classifier is None or target_category not in LABELS:
            return []
        classes = list(self._classifier.classes_)
        if target_category not in classes:
            return []
        cls_idx = classes.index(target_category)

        X = self._vectorizer.transform([normalized_text])
        active_indices = X.nonzero()[1]
        if len(active_indices) == 0:
            return []

        coefs = [est.estimator.coef_[cls_idx] for est in self._classifier.calibrated_classifiers_]
        mean_coef = np.mean(coefs, axis=0)
        feature_names = self._vectorizer.get_feature_names_out()

        scored: list[tuple[float, str]] = []
        for idx in active_indices:
            weight = float(mean_coef[idx])
            token = str(feature_names[idx])
            if weight > 0.0 and _SHORT_TEXT_TOKEN not in token:
                scored.append((weight, token))

        scored.sort(key=lambda pair: pair[0], reverse=True)
        return [tok for _, tok in scored[:limit]]

    def predict(
        self,
        raw_text: str,
        has_face: bool = False,
        line_count: int = 0,
        kv_line_ratio: float = 0.0,
        code_kinds: Collection[str] = (),
    ) -> ClassificationResult:
        """Predict document category with multimodal priors and token-level explainability."""
        with self._lock:
            if self._metrics is None:
                self.load_or_train()
            assert self._metrics is not None
            model_version = self._metrics.model_version

            normalized_text = normalize_text(raw_text)
            has_receipt_code = "fiscal_receipt" in code_kinds
            has_payment_code = "payment" in code_kinds
            if normalized_text == "" and not has_face:
                return ClassificationResult(
                    predicted_category="Unknown",
                    confidence=0.0,
                    probabilities=dict.fromkeys(LABELS, 0.0),
                    model_version=model_version,
                    explainability=ExplainabilityInfo(
                        top_tokens=[],
                        signals=["Empty OCR text"],
                    ),
                )

            if normalized_text == "" and has_face:
                return ClassificationResult(
                    predicted_category="IdCard",
                    confidence=0.55,
                    probabilities={label: 0.55 if label == "IdCard" else 0.15 for label in LABELS},
                    model_version=model_version,
                    explainability=ExplainabilityInfo(
                        top_tokens=[],
                        signals=["Portrait face detected on image with minimal text"],
                    ),
                )

            scores = self._predict_base_probabilities(normalized_text)
            signals: list[str] = []
            wc = len(normalized_text.split())

            if has_face:
                scores["IdCard"] += 0.35
                signals.append("Face detected (+IdCard prior)")

            if wc > 220 and not has_face:
                scores["Document"] += 0.18
                signals.append("Long prose document (>220 tokens)")

            colon_kv_count = sum(1 for ln in raw_text.splitlines() if _KV_LINE_RE.match(ln))
            is_key_value_layout = kv_line_ratio >= 0.25 or colon_kv_count >= 4
            # Invoices have such lines too, so the layout must not outvote words that say invoice.
            if is_key_value_layout and not has_face and max(scores, key=lambda k: scores[k]) != "Invoice":
                scores["Form"] += 0.15
                signals.append("Structured key-value form layout detected")

            if has_receipt_code:
                scores["Invoice"] += 1.0
                signals.append("Fiscal receipt code found")
            elif has_payment_code:
                scores["Invoice"] += 0.35
                signals.append("Payment code found")

            total = sum(scores.values())
            probabilities = {k: (v / total if total > 0 else 0.0) for k, v in scores.items()}

            best_label = max(LABELS, key=lambda lbl: probabilities[lbl])
            best_prob = probabilities[best_label]
            predicted_category: DocumentCategory = "Unknown" if best_prob < 0.40 else best_label  # type: ignore[assignment]

            top_tokens = self._extract_top_tokens(normalized_text, best_label)
            return ClassificationResult(
                predicted_category=predicted_category,
                confidence=float(best_prob),
                probabilities=probabilities,
                model_version=model_version,
                explainability=ExplainabilityInfo(top_tokens=top_tokens, signals=signals),
            )

    def _rewrite_active_samples(self) -> None:
        tmp_path = self.active_learning_path.with_suffix(".tmp")
        with tmp_path.open("w", encoding="utf-8") as f:
            for record in self._active_samples:
                f.write(json.dumps(record, ensure_ascii=False) + "\n")
        tmp_path.replace(self.active_learning_path)

    def remove_active_learning_samples(self, source: str) -> ModelMetrics:
        """Forget every sample one source confirmed, and retrain without them if there were any."""
        with self._lock:
            removed = [r for r in self._active_samples if r.get("source") == source]
            if not removed:
                return self.get_metrics()

            self._active_samples = [r for r in self._active_samples if r.get("source") != source]
            self._known_hashes -= {r["content_hash"] for r in removed}
            self._rewrite_active_samples()
            return self.train_and_evaluate()

    def add_active_learning_sample(
        self,
        raw_text: str,
        category: TrainableCategory,
        has_face: bool = False,
        auto_retrain: bool = True,
        source: str = "",
    ) -> ActiveLearningSampleResult:
        """Store a deduplicated (or relabeled) sample in active_learning_path and retrain periodically."""
        with self._lock:
            if self._metrics is None:
                self.load_or_train()
            assert self._metrics is not None

            normalized_text = normalize_text(raw_text)
            if len(normalized_text.split()) < 2:
                return ActiveLearningSampleResult(
                    accepted=False,
                    deduplicated=False,
                    content_hash="",
                    total_active_samples=len(self._active_samples),
                    retrained=False,
                    model_version=self._metrics.model_version,
                )

            h = _content_hash(normalized_text)
            existing = next((r for r in self._active_samples if r["content_hash"] == h), None)
            if existing is not None and existing["category"] != category:
                # A reviewer corrected an earlier confirmation: the latest label wins.
                existing["category"] = category
                existing["has_face"] = has_face
                self._rewrite_active_samples()
                return ActiveLearningSampleResult(
                    accepted=True,
                    deduplicated=False,
                    content_hash=h,
                    total_active_samples=len(self._active_samples),
                    retrained=False,
                    model_version=self._metrics.model_version,
                )

            if h in self._known_hashes:
                return ActiveLearningSampleResult(
                    accepted=False,
                    deduplicated=True,
                    content_hash=h,
                    total_active_samples=len(self._active_samples),
                    retrained=False,
                    model_version=self._metrics.model_version,
                )

            record = {
                "text": raw_text,
                "normalized_text": normalized_text,
                "category": category,
                "has_face": has_face,
                "content_hash": h,
                "source": source,
                "created_at_utc": datetime.now(timezone.utc).isoformat(),
            }
            self.active_learning_path.parent.mkdir(parents=True, exist_ok=True)
            with self.active_learning_path.open("a", encoding="utf-8") as f:
                f.write(json.dumps(record, ensure_ascii=False) + "\n")

            self._active_samples.append(record)
            self._known_hashes.add(h)
            total_active = len(self._active_samples)

            retrained = False
            if auto_retrain and self.auto_retrain_every > 0 and (total_active % self.auto_retrain_every == 0):
                self.train_and_evaluate()
                retrained = True

            return ActiveLearningSampleResult(
                accepted=True,
                deduplicated=False,
                content_hash=h,
                total_active_samples=total_active,
                retrained=retrained,
                model_version=self._metrics.model_version,
            )
