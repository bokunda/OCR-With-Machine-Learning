from io import BytesIO
import shutil

import cv2
import numpy as np
from PIL import Image
import pymupdf as fitz
import pytest

from app.ocr.doubt import weakest_spot
from app.ocr.engine import OcrEngine
from app.ocr.pdf_renderer import MAX_FILE_BYTES, MAX_PAGE_SIDE_PX, InvalidDocumentError, load_document_pages
from app.vision.face_detector import FaceDetector
from app.vision.preprocess import preprocess_for_ocr

from pathlib import Path

SAMPLE_DIR = Path(__file__).resolve().parents[3] / "sample-documents"


def _make_blank_png_bytes(width: int = 600, height: int = 400) -> bytes:
    img = Image.new("RGB", (width, height), color=(255, 255, 255))
    buf = BytesIO()
    img.save(buf, format="PNG")
    return buf.getvalue()


def _make_2_page_pdf_bytes() -> bytes:
    doc = fitz.open()
    page1 = doc.new_page(width=595, height=842)
    page1.insert_text((72, 100), "Quarterly Engineering Architecture Review", fontsize=18)
    page1.insert_text((72, 140), "Author: Alice Johnson", fontsize=12)

    page2 = doc.new_page(width=595, height=842)
    page2.insert_text((72, 100), "Page Two Budget Approval Summary", fontsize=18)
    page2.insert_text((72, 140), "Total Approved: $12,500 USD", fontsize=12)

    pdf_bytes = doc.tobytes()
    doc.close()
    return pdf_bytes


def test_face_detector_real_samples():
    detector = FaceDetector()

    id_img = cv2.imread(str(SAMPLE_DIR / "id-driver-license.png"))
    assert id_img is not None
    id_faces = detector.detect_faces(id_img)
    assert len(id_faces) >= 1
    for box in id_faces:
        assert 0.0 <= box.x1 < box.x2 <= 1.0
        assert 0.0 <= box.y1 < box.y2 <= 1.0

    for text_only_name in ("form-application.jpg", "doc-article.jpg", "doc-serbian-enzynorm.png"):
        img = cv2.imread(str(SAMPLE_DIR / text_only_name))
        assert img is not None
        faces = detector.detect_faces(img)
        assert len(faces) == 0, f"Unexpected face detected in {text_only_name}: {faces}"


def test_preprocess_and_rapidocr_on_serbian_sample_and_blank_image():
    raw_bytes = (SAMPLE_DIR / "doc-serbian-enzynorm.png").read_bytes()
    pages, needs_png_export = load_document_pages(raw_bytes, "doc-serbian-enzynorm.png")
    assert len(pages) == 1
    assert needs_png_export is False

    processed = preprocess_for_ocr(pages[0])
    # Image is 480x305 (<600), so preprocess_for_ocr upscales 2x
    assert processed.shape[0] == pages[0].shape[0] * 2
    assert processed.shape[1] == pages[0].shape[1] * 2

    engine = OcrEngine()
    assert "rapidocr" in engine.available_backends()

    lines, backend = engine.extract_lines(pages[0])
    assert backend == "rapidocr"
    assert len(lines) >= 3
    for idx, line in enumerate(lines):
        assert line.line_index == idx
        assert line.text.strip() != ""
        assert 0.0 <= line.confidence <= 1.0
        assert 0.0 <= line.bbox.x1 <= line.bbox.x2 <= 1.0
        assert 0.0 <= line.bbox.y1 <= line.bbox.y2 <= 1.0

    joined = " ".join(ln.text.lower() for ln in lines)
    assert "uzivajte" in joined or "enzynorm" in joined or "hrani" in joined

    blank_pages, _ = load_document_pages(_make_blank_png_bytes(), "blank.png")
    blank_lines, blank_backend = engine.extract_lines(blank_pages[0])
    assert blank_backend == "rapidocr"
    assert blank_lines == []


def test_load_document_pages_pdf_and_tiff():
    pdf_bytes = _make_2_page_pdf_bytes()
    pages, needs_png_export = load_document_pages(pdf_bytes, "multi.pdf")
    assert needs_png_export is True
    assert len(pages) == 2

    engine = OcrEngine()
    p1_lines, _ = engine.extract_lines(pages[0])
    p2_lines, _ = engine.extract_lines(pages[1])
    assert any("architecture" in ln.text.lower() or "quarterly" in ln.text.lower() for ln in p1_lines)
    assert any("budget" in ln.text.lower() or "page two" in ln.text.lower() for ln in p2_lines)

    # TIFF sets needs_png_export = True
    tiff_buf = BytesIO()
    Image.new("RGB", (200, 100), color=(250, 250, 250)).save(tiff_buf, format="TIFF")
    tiff_pages, tiff_export = load_document_pages(tiff_buf.getvalue(), "scan.tiff")
    assert len(tiff_pages) == 1
    assert tiff_export is True


def test_load_document_pages_validation_errors():
    with pytest.raises(InvalidDocumentError):
        load_document_pages(b"", "empty.png")

    with pytest.raises(InvalidDocumentError):
        load_document_pages(b"x" * (MAX_FILE_BYTES + 1), "too_big.png")

    with pytest.raises(InvalidDocumentError):
        load_document_pages(b"MZ_not_an_image_payload", "fake.png")

    with pytest.raises(InvalidDocumentError):
        load_document_pages(b"%PDF-1.4\ncorrupt-stream", "broken.pdf")

    # Encrypted PDF must raise InvalidDocumentError
    doc = fitz.open()
    p = doc.new_page()
    p.insert_text((72, 72), "Secret")
    encrypted_bytes = doc.tobytes(
        encryption=fitz.PDF_ENCRYPT_AES_256,
        owner_pw="owner123",
        user_pw="user123",
    )
    doc.close()
    with pytest.raises(InvalidDocumentError):
        load_document_pages(encrypted_bytes, "encrypted.pdf")


def test_load_document_pages_decompression_bomb_maps_to_invalid_document_error(
    monkeypatch: pytest.MonkeyPatch,
):
    png_bytes = _make_blank_png_bytes(width=100, height=100)
    monkeypatch.setattr(Image, "MAX_IMAGE_PIXELS", 10)
    with pytest.raises(InvalidDocumentError, match="Invalid or unsupported image file"):
        load_document_pages(png_bytes, "bomb.png")


def test_ocr_engine_tesseract_multilingual_branch(monkeypatch: pytest.MonkeyPatch):
    monkeypatch.setattr(shutil, "which", lambda name: "/usr/bin/tesseract" if name == "tesseract" else None)

    captured: dict = {}

    def fake_image_to_data(img, lang=None, output_type=None):
        captured["lang"] = lang
        captured["shape"] = img.shape
        return {
            "block_num": [1, 1, 1, 1, 1, 1],
            "par_num": [1, 1, 1, 1, 1, 1],
            "line_num": [1, 1, 2, 2, 2, 2],
            "left": [100, 210, 100, 200, 262, 600],
            "top": [50, 52, 150, 150, 152, 152],
            "width": [90, 80, 70, 50, 40, 80],
            "height": [30, 28, 30, 30, 28, 28],
            "conf": ["95", "85", "-1", "90", "80", "70"],
            "text": ["LIČNA", "KARTA", "", "Ime:", "Marko", "Pol"],
        }

    import pytesseract

    monkeypatch.setattr(pytesseract, "image_to_data", fake_image_to_data)

    engine = OcrEngine()
    assert engine.available_backends() == ["rapidocr", "tesseract"]

    sample_img = np.full((600, 800, 3), 255, dtype=np.uint8)
    lines, backend = engine.extract_lines(sample_img, language_hint="srp")
    assert backend == "tesseract"
    assert captured["lang"] == "srp+srp_latn+eng"
    # "Pol" stands far to the right, in another column, so it is a line of its own.
    assert [line.text for line in lines] == ["LIČNA KARTA", "Ime: Marko", "Pol"]

    assert lines[0].line_index == 0
    assert lines[0].text == "LIČNA KARTA"
    assert lines[0].confidence == pytest.approx(0.90)
    assert lines[0].bbox.x1 == pytest.approx(100 / 800)
    assert lines[0].bbox.x2 == pytest.approx(290 / 800)
    assert lines[0].bbox.y1 == pytest.approx(50 / 600)
    assert lines[0].bbox.y2 == pytest.approx(80 / 600)

    assert lines[1].line_index == 1
    assert lines[1].text == "Ime: Marko"
    assert lines[1].confidence == pytest.approx(0.85)


def test_oversized_pdf_page_is_rendered_at_bounded_resolution():
    doc = fitz.open()
    doc.new_page(width=14400, height=7200)
    raw = doc.tobytes()
    doc.close()

    pages, _ = load_document_pages(raw, "poster.pdf")
    assert max(pages[0].shape[:2]) <= MAX_PAGE_SIDE_PX + 1


def test_tesseract_hint_is_normalized_and_missing_binary_falls_back(monkeypatch: pytest.MonkeyPatch):
    import pytesseract

    calls: list[str] = []

    def missing_binary(img, lang=None, output_type=None):
        calls.append(lang)
        raise pytesseract.TesseractNotFoundError()

    monkeypatch.setattr(shutil, "which", lambda name: "/usr/bin/tesseract")
    monkeypatch.setattr(pytesseract, "image_to_data", missing_binary)

    blank = np.full((600, 800, 3), 255, dtype=np.uint8)
    lines, backend = OcrEngine().extract_lines(blank, language_hint=" SRP ")
    assert len(calls) == 1
    assert backend == "rapidocr"
    assert lines == []


def test_lines_with_a_dropped_space_or_weak_character_are_not_reported_as_certain():
    engine = OcrEngine()

    def confidences(name: str) -> dict[str, float]:
        pages, _ = load_document_pages((SAMPLE_DIR / name).read_bytes(), name)
        lines, _ = engine.extract_lines(pages[0])
        return {line.text: line.confidence for line in lines}

    id_card = confidences("id-driver-license.png")
    # The card says "E NONE" and "DRIVER LICENSE".
    assert id_card["ENONE"] < 0.95
    assert id_card["DRIVERLICENSE"] < 0.95
    assert id_card["MOTORIST"] > 0.95
    assert id_card["2345 ANYWHERE STREET"] > 0.95

    form = confidences("form-application.jpg")
    weak = next(conf for text, conf in form.items() if text.startswith("Please send copy"))
    # Lowered, but still above the score at which RapidOCR drops a line.
    assert 0.5 <= weak < 0.6
    assert form["Rental Invoice"] > 0.95


def test_weakest_spot():
    space = 3

    def steps(*rows: list[float]) -> np.ndarray:
        return np.array(rows, dtype=np.float32)

    sure_a, sure_b, blank = [0, 1, 0, 0], [0, 0, 1, 0], [1, 0, 0, 0]
    assert weakest_spot(steps(sure_a, blank, sure_b), space) == 1.0
    assert weakest_spot(steps(blank, blank), space) == 1.0
    assert weakest_spot(steps(sure_a, [0.7, 0, 0, 0.3], sure_b), space) == pytest.approx(0.7)
    # A space that was read is no dropped space, however unsure.
    assert weakest_spot(steps(sure_a, [0.45, 0, 0, 0.55], sure_b), space) == 1.0
    assert weakest_spot(steps(sure_a, [0.3, 0.2, 0.5, 0]), space) == pytest.approx(0.5)


def test_tesseract_line_is_as_sure_as_its_weak_word(monkeypatch: pytest.MonkeyPatch):
    import pytesseract

    monkeypatch.setattr(shutil, "which", lambda name: "/usr/bin/tesseract")
    monkeypatch.setattr(
        pytesseract,
        "image_to_data",
        lambda *args, **kwargs: {
            "block_num": [1, 1],
            "par_num": [1, 1],
            "line_num": [1, 1],
            "left": [0, 50],
            "top": [0, 0],
            "width": [40, 40],
            "height": [20, 20],
            "conf": ["97", "41"],
            "text": ["Ime:", "Mzrko"],
        },
    )
    lines, _ = OcrEngine().extract_lines(np.full((600, 800, 3), 255, dtype=np.uint8), language_hint="srp")
    assert lines[0].confidence == pytest.approx(0.41)
