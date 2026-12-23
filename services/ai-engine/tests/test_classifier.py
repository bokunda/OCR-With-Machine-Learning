import json
from pathlib import Path

import pytest

from app.ml.classifier import DocumentClassifier
from app.schemas import ActiveLearningSampleResult, ClassificationResult, ModelMetrics


SEED_CSV_PATH = Path(__file__).resolve().parent.parent / "data" / "seed_dataset.csv"


def _make_classifier(tmp_path: Path, auto_retrain_every: int = 5) -> DocumentClassifier:
    models_dir = tmp_path / "models"
    active_learning_path = tmp_path / "active_learning.jsonl"
    return DocumentClassifier(
        seed_csv_path=SEED_CSV_PATH,
        models_dir=models_dir,
        active_learning_path=active_learning_path,
        auto_retrain_every=auto_retrain_every,
    )


def test_load_or_train_on_real_seed_dataset(tmp_path: Path):
    clf = _make_classifier(tmp_path)
    metrics = clf.load_or_train()

    assert isinstance(metrics, ModelMetrics)
    assert metrics.model_version == "v1"
    assert metrics.total_samples == 511
    assert metrics.seed_samples == 511
    assert metrics.active_learning_samples == 0
    assert metrics.labels == ["IdCard", "Document", "Form", "Invoice"]
    assert metrics.class_counts == {"IdCard": 164, "Document": 208, "Form": 70, "Invoice": 69}
    assert metrics.macro_f1 >= 0.92
    assert metrics.accuracy >= 0.92
    assert metrics.per_class["Invoice"].f1 >= 0.95
    assert len(metrics.confusion_matrix) == 4
    assert all(len(row) == 4 for row in metrics.confusion_matrix)
    assert sum(sum(row) for row in metrics.confusion_matrix) == 511
    assert set(metrics.per_class.keys()) == {"IdCard", "Document", "Form", "Invoice"}
    assert len(metrics.history) == 1
    assert metrics.history[0].model_version == "v1"

    assert (tmp_path / "models" / "model_v1.joblib").exists()
    assert (tmp_path / "models" / "metrics_v1.json").exists()

    # Subsequent load_or_train reuses persisted v1 without retraining
    clf_reloaded = _make_classifier(tmp_path)
    reloaded_metrics = clf_reloaded.load_or_train()
    assert reloaded_metrics.model_version == "v1"
    assert reloaded_metrics.trained_at_utc == metrics.trained_at_utc


def test_predict_empty_text_without_and_with_face(tmp_path: Path):
    clf = _make_classifier(tmp_path)
    clf.load_or_train()

    res_no_face = clf.predict("   \n\t ", has_face=False)
    assert isinstance(res_no_face, ClassificationResult)
    assert res_no_face.predicted_category == "Unknown"
    assert res_no_face.confidence == 0.0
    assert res_no_face.probabilities == {"IdCard": 0.0, "Document": 0.0, "Form": 0.0, "Invoice": 0.0}
    assert "Empty OCR text" in res_no_face.explainability.signals

    res_with_face = clf.predict("", has_face=True)
    assert res_with_face.predicted_category == "IdCard"
    assert res_with_face.confidence == pytest.approx(0.55)
    assert res_with_face.probabilities == {"IdCard": 0.55, "Document": 0.15, "Form": 0.15, "Invoice": 0.15}
    assert "Portrait face detected on image with minimal text" in res_with_face.explainability.signals


def test_predict_multimodal_priors_and_explainability(tmp_path: Path):
    clf = _make_classifier(tmp_path)
    clf.load_or_train()

    # IdCard with face prior
    id_res = clf.predict(
        "REPUBLIC OF SERBIA IDENTITY CARD SURNAME PETROVIC GIVEN NAME MARKO DOB 12.05.1990 ID NO 004512389",
        has_face=True,
    )
    assert id_res.predicted_category == "IdCard"
    assert sum(id_res.probabilities.values()) == pytest.approx(1.0, abs=1e-6)
    assert "Face detected (+IdCard prior)" in id_res.explainability.signals
    assert len(id_res.explainability.top_tokens) > 0

    # Long prose document (>220 normalized tokens)
    prose_words = " ".join(["contract", "agreement", "clause", "obligation", "jurisdiction", "arbitration", "party", "signature"] * 35)
    doc_res = clf.predict(prose_words, has_face=False)
    assert doc_res.predicted_category == "Document"
    assert sum(doc_res.probabilities.values()) == pytest.approx(1.0, abs=1e-6)
    assert "Long prose document (>220 tokens)" in doc_res.explainability.signals

    # Structured form with key-value lines
    form_text = "\n".join([
        "Application Form",
        "Applicant Name: Jane Doe",
        "Address: 123 Main Street",
        "Phone Number: 555-0192",
        "Email Address: jane@example.com",
        "Account Number: 987654321",
        "Signature Date: 2026-01-15",
    ])
    form_res = clf.predict(form_text, has_face=False, line_count=7, kv_line_ratio=6 / 7)
    assert form_res.predicted_category == "Form"
    assert sum(form_res.probabilities.values()) == pytest.approx(1.0, abs=1e-6)
    assert "Structured key-value form layout detected" in form_res.explainability.signals


def test_predict_unknown_when_max_probability_below_threshold(tmp_path: Path, monkeypatch: pytest.MonkeyPatch):
    clf = _make_classifier(tmp_path)
    clf.load_or_train()

    # Force base probabilities to be nearly uniform so max < 0.40
    monkeypatch.setattr(
        clf,
        "_predict_base_probabilities",
        lambda norm_text: {"IdCard": 0.27, "Document": 0.25, "Form": 0.24, "Invoice": 0.24},
    )
    res = clf.predict("ambiguous short sample text", has_face=False)
    assert res.predicted_category == "Unknown"
    assert max(res.probabilities.values()) < 0.40


def test_active_learning_deduplication_and_retrain_version_increment(tmp_path: Path):
    clf = _make_classifier(tmp_path, auto_retrain_every=2)
    v1_metrics = clf.load_or_train()
    assert v1_metrics.model_version == "v1"

    # Too short (<2 normalized tokens)
    short_res = clf.add_active_learning_sample("id", "IdCard")
    assert isinstance(short_res, ActiveLearningSampleResult)
    assert short_res.accepted is False
    assert short_res.deduplicated is False

    # Sample 1: unique
    sample1 = "driver license republic slovenia surname novak given name luka date birth 04.04.1992 expiry 04.04.2032"
    res1 = clf.add_active_learning_sample(sample1, "IdCard", has_face=True)
    assert res1.accepted is True
    assert res1.deduplicated is False
    assert res1.total_active_samples == 1
    assert res1.retrained is False
    assert res1.model_version == "v1"

    # Duplicate of sample 1 (with slightly different punctuation/numbers -> same normalized text)
    dup_res = clf.add_active_learning_sample(sample1.upper() + "!", "IdCard", has_face=True)
    assert dup_res.accepted is False
    assert dup_res.deduplicated is True
    assert dup_res.total_active_samples == 1
    assert dup_res.retrained is False

    # Sample 2: triggers auto-retrain to v2
    sample2 = "employee onboarding registration form department engineering start date 2026-05-01 salary $4500 bank routing"
    res2 = clf.add_active_learning_sample(sample2, "Form", has_face=False)
    assert res2.accepted is True
    assert res2.deduplicated is False
    assert res2.total_active_samples == 2
    assert res2.retrained is True
    assert res2.model_version == "v2"

    assert (tmp_path / "models" / "model_v2.joblib").exists()
    metrics_v2_data = json.loads((tmp_path / "models" / "metrics_v2.json").read_text(encoding="utf-8"))
    assert metrics_v2_data["model_version"] == "v2"
    assert metrics_v2_data["total_samples"] == 513
    assert metrics_v2_data["active_learning_samples"] == 2
    assert len(metrics_v2_data["history"]) == 2
    assert [h["model_version"] for h in metrics_v2_data["history"]] == ["v1", "v2"]

    # Reloading picks v2 automatically
    clf2 = _make_classifier(tmp_path, auto_retrain_every=2)
    loaded = clf2.load_or_train()
    assert loaded.model_version == "v2"
    assert loaded.total_samples == 513


def test_active_learning_relabel_replaces_earlier_category(tmp_path: Path):
    clf = _make_classifier(tmp_path)
    text = "membership card holder name number valid until issued library branch"
    assert clf.add_active_learning_sample(text, "Form").accepted is True

    relabel = clf.add_active_learning_sample(text, "IdCard")
    assert relabel.accepted is True
    assert relabel.deduplicated is False
    assert relabel.total_active_samples == 1

    # The correction survives a restart and is not stored twice.
    lines = (tmp_path / "active_learning.jsonl").read_text(encoding="utf-8").splitlines()
    assert [json.loads(line)["category"] for line in lines] == ["IdCard"]
    assert _make_classifier(tmp_path).add_active_learning_sample(text, "IdCard").deduplicated is True


def test_remove_active_learning_samples_forgets_only_one_source(tmp_path: Path):
    clf = _make_classifier(tmp_path)
    clf.add_active_learning_sample("visitor sample about nothing", "Form", source="demo")
    clf.add_active_learning_sample("kept sample about something", "Document", source="user")
    before = clf.get_metrics().model_version

    metrics = clf.remove_active_learning_samples("demo")
    assert metrics.active_learning_samples == 1
    assert metrics.model_version != before
    assert clf.remove_active_learning_samples("demo").model_version == metrics.model_version

    # Forgotten samples stay forgotten after a restart and may be taught again.
    reloaded = _make_classifier(tmp_path)
    assert reloaded.add_active_learning_sample("kept sample about something", "Document").deduplicated is True
    assert reloaded.add_active_learning_sample("visitor sample about nothing", "Form").accepted is True


def test_model_made_for_other_categories_is_trained_again_and_keeps_confirmations(tmp_path: Path):
    clf = _make_classifier(tmp_path)
    clf.add_active_learning_sample("kept sample about something", "Form", source="user")
    clf.train_and_evaluate()
    metrics_path = tmp_path / "models" / "metrics_v2.json"
    old = json.loads(metrics_path.read_text(encoding="utf-8"))
    old["labels"] = ["IdCard", "Document", "Form"]
    metrics_path.write_text(json.dumps(old), encoding="utf-8")

    metrics = _make_classifier(tmp_path).load_or_train()
    assert metrics.model_version == "v3"
    assert metrics.labels == ["IdCard", "Document", "Form", "Invoice"]
    assert metrics.active_learning_samples == 1


def test_serbian_papers_are_told_apart_in_either_script(tmp_path: Path):
    clf = _make_classifier(tmp_path)
    invoice = "Faktura broj 12 Prodavac Kupac PIB Osnovica PDV 20% Ukupno za plaćanje Rok plaćanja"
    papers = {
        "Invoice": [invoice, "Фактура број 12 Продавац Купац ПИБ Основица ПДВ 20% Укупно за плаћање Рок плаћања"],
        "Document": ["Ugovor o radu. Poslodavac i zaposleni su saglasni da zaposleni zasniva radni odnos. Član 1."],
        "IdCard": ["РЕПУБЛИКА СРБИЈА ЛИЧНА КАРТА Презиме Име Датум рођења Важи до"],
        "Form": ["Zahtev za upis podaci o podnosiocu zahteva ime i prezime JMBG adresa potpis podnosioca"],
    }
    for category, texts in papers.items():
        for text in texts:
            assert clf.predict(text).predicted_category == category, text

    # Labels with values are how forms look, but an invoice stays an invoice.
    assert clf.predict(invoice, kv_line_ratio=0.8).predicted_category == "Invoice"


def test_codes_say_that_it_is_a_bill(tmp_path: Path):
    clf = _make_classifier(tmp_path)
    receipt = clf.predict("sreta kafa sok", code_kinds={"fiscal_receipt"})
    assert receipt.predicted_category == "Invoice"
    assert "Fiscal receipt code found" in receipt.explainability.signals
    assert not any("mark" in token for token in receipt.explainability.top_tokens)
