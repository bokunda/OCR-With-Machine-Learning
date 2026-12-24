import logging
import shutil
import threading

import cv2
import numpy as np
import pytesseract
from pytesseract import Output
from rapidocr import RapidOCR

from app.ocr.doubt import WEAK_CHARACTER_MAX, report_weakest_spots
from app.schemas import BoundingBox, OcrLineDto
from app.vision.geometry import clamp01
from app.vision.preprocess import preprocess_for_ocr

logger = logging.getLogger(__name__)

_TESSERACT_LANG_HINTS = frozenset({"srp", "srp_latn", "multilingual"})


# Text, confidence, left, top, right, bottom.
_Word = tuple[str, float, int, int, int, int]


def _sort_and_index(items: list[tuple[str, float, BoundingBox]]) -> list[OcrLineDto]:
    items.sort(key=lambda item: (round(item[2].y1, 2), item[2].x1))
    return [
        OcrLineDto(
            line_index=idx,
            text=text,
            confidence=clamp01(conf),
            bbox=bbox,
        )
        for idx, (text, conf, bbox) in enumerate(items)
    ]


def _split_at_wide_gaps(words: list[_Word]) -> list[list[_Word]]:
    """
    Tesseract reads straight across columns and table cells. A gap much wider than a space starts a new line, which is
    also how RapidOCR reports them.
    """
    words = sorted(words, key=lambda word: word[2])
    widest_space = 1.5 * float(np.median([bottom - top for *_, top, _, bottom in words]))
    parts = [[words[0]]]
    for word in words[1:]:
        if word[2] - max(previous[4] for previous in parts[-1]) > widest_space:
            parts.append([])
        parts[-1].append(word)
    return parts


class OcrEngine:
    """Dual local OCR engine: RapidOCR (default) + optional Tesseract for Serbian/multilingual."""

    def __init__(self) -> None:
        self._rapid = RapidOCR(params={"Global.log_level": "warning"})
        report_weakest_spots(self._rapid)
        self._lock = threading.Lock()

    def available_backends(self) -> list[str]:
        backends = ["rapidocr"]
        if shutil.which("tesseract") is not None:
            backends.append("tesseract")
        return backends

    def _extract_with_tesseract(self, processed_img: np.ndarray) -> list[OcrLineDto]:
        h, w = processed_img.shape[:2]
        rgb = cv2.cvtColor(processed_img, cv2.COLOR_BGR2RGB)
        data = pytesseract.image_to_data(rgb, lang="srp+srp_latn+eng", output_type=Output.DICT)

        grouped: dict[tuple[int, int, int], list[_Word]] = {}
        n_rows = len(data.get("text", []))
        for i in range(n_rows):
            word = str(data["text"][i]).strip()
            if not word:
                continue
            try:
                conf = float(data["conf"][i])
            except (TypeError, ValueError):
                continue
            if conf <= 0:
                continue

            key = (
                int(data["block_num"][i]),
                int(data["par_num"][i]),
                int(data["line_num"][i]),
            )
            left = int(data["left"][i])
            top = int(data["top"][i])
            right = left + int(data["width"][i])
            bottom = top + int(data["height"][i])
            grouped.setdefault(key, []).append((word, conf, left, top, right, bottom))

        raw_lines: list[tuple[str, float, BoundingBox]] = []
        for words in (part for row in grouped.values() for part in _split_at_wide_gaps(row)):
            line_text = " ".join(entry[0] for entry in words)
            confidence = (sum(entry[1] for entry in words) / len(words)) / 100.0
            weakest_word = min(entry[1] for entry in words) / 100.0
            if weakest_word < WEAK_CHARACTER_MAX:
                confidence = weakest_word
            x1 = min(entry[2] for entry in words) / w
            y1 = min(entry[3] for entry in words) / h
            x2 = max(entry[4] for entry in words) / w
            y2 = max(entry[5] for entry in words) / h
            raw_lines.append(
                (
                    line_text,
                    confidence,
                    BoundingBox(
                        x1=clamp01(x1),
                        y1=clamp01(y1),
                        x2=clamp01(x2),
                        y2=clamp01(y2),
                    ),
                )
            )
        return _sort_and_index(raw_lines)

    def _extract_with_rapidocr(self, processed_img: np.ndarray) -> list[OcrLineDto]:
        h, w = processed_img.shape[:2]
        with self._lock:
            result = self._rapid(processed_img)

        # All three are None when nothing was detected.
        if result.boxes is None or result.txts is None or result.scores is None:
            return []

        raw_lines: list[tuple[str, float, BoundingBox]] = []
        for quad, text, score in zip(result.boxes, result.txts, result.scores, strict=True):
            cleaned = str(text).strip()
            if not cleaned:
                continue
            try:
                conf = float(score)
            except (TypeError, ValueError):
                conf = 0.0

            xs = [float(pt[0]) for pt in quad]
            ys = [float(pt[1]) for pt in quad]
            bbox = BoundingBox(
                x1=clamp01(min(xs) / w),
                y1=clamp01(min(ys) / h),
                x2=clamp01(max(xs) / w),
                y2=clamp01(max(ys) / h),
            )
            raw_lines.append((cleaned, conf, bbox))

        return _sort_and_index(raw_lines)

    def extract_lines(
        self,
        bgr_image: np.ndarray,
        language_hint: str = "auto",
    ) -> tuple[list[OcrLineDto], str]:
        """Run preprocessing + OCR and return normalized top-to-bottom OcrLineDtos."""
        hint = (language_hint or "").strip().lower()
        if shutil.which("tesseract") is not None and hint in _TESSERACT_LANG_HINTS:
            try:
                return self._extract_with_tesseract(preprocess_for_ocr(bgr_image)), "tesseract"
            except (pytesseract.TesseractError, pytesseract.TesseractNotFoundError) as exc:
                logger.warning("Tesseract failed (%s); falling back to RapidOCR.", exc)

        # RapidOCR scales its own input; upscaling first makes it misread small scans.
        return self._extract_with_rapidocr(preprocess_for_ocr(bgr_image, upscale_small=False)), "rapidocr"
