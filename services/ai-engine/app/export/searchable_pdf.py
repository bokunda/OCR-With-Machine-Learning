from io import BytesIO
from pathlib import Path

from PIL import Image, ImageOps
import pymupdf

from app.ocr.pdf_renderer import MAX_FILE_BYTES, InvalidDocumentError
from app.schemas import BoundingBox, TextLine, TextPage

# Covers Latin with č, ć, š, đ, ž and Cyrillic. It ships with pymupdf-fonts, so no system font is needed.
_FONT_NAME = "notos"
_A4_LONG_SIDE_PT = 842
_JPEG_QUALITY = 90
_EXIF_ORIENTATION = 0x0112


def build_searchable_pdf(file_bytes: bytes, filename: str, pages: list[TextPage]) -> bytes:
    """Return the document as a PDF that looks the same, with the given text invisibly on top of it."""
    if not file_bytes:
        raise InvalidDocumentError("Uploaded file is empty (0 bytes).")
    if len(file_bytes) > MAX_FILE_BYTES:
        raise InvalidDocumentError(f"Uploaded file exceeds 20 MB limit ({len(file_bytes)} bytes).")

    is_pdf = file_bytes.startswith(b"%PDF-") or Path(filename or "").suffix.lower() == ".pdf"
    doc = _open_pdf(file_bytes) if is_pdf else _image_to_pdf(file_bytes)
    try:
        font = pymupdf.Font(_FONT_NAME)
        for text_page in pages:
            if 1 <= text_page.page_number <= doc.page_count:
                _write_invisible_text(doc[text_page.page_number - 1], text_page.lines, font)
        doc.subset_fonts()
        return doc.tobytes(garbage=3, deflate=True)
    finally:
        doc.close()


def _open_pdf(file_bytes: bytes) -> pymupdf.Document:
    try:
        doc = pymupdf.open(stream=file_bytes, filetype="pdf")
    except Exception as exc:
        raise InvalidDocumentError(f"Invalid or corrupt PDF document: {exc}") from exc
    if doc.needs_pass or doc.page_count == 0:
        doc.close()
        raise InvalidDocumentError("PDF is encrypted or contains zero pages.")
    return doc


def _image_to_pdf(file_bytes: bytes) -> pymupdf.Document:
    try:
        with Image.open(BytesIO(file_bytes)) as img:
            width, height = img.size
            orientation = img.getexif().get(_EXIF_ORIENTATION, 1)
            if img.format in {"JPEG", "PNG"} and orientation == 1:
                embedded = file_bytes
            else:
                # Lines were read from the upright image, so the PDF must hold that one too.
                upright = ImageOps.exif_transpose(img)
                width, height = upright.size
                buffer = BytesIO()
                upright.convert("RGB").save(buffer, "JPEG", quality=_JPEG_QUALITY)
                embedded = buffer.getvalue()
    except Exception as exc:
        raise InvalidDocumentError(f"Invalid or unsupported image file: {exc}") from exc

    scale = _A4_LONG_SIDE_PT / max(width, height)
    doc = pymupdf.open()
    page = doc.new_page(width=width * scale, height=height * scale)
    page.insert_image(page.rect, stream=embedded)
    return doc


def _write_invisible_text(page: pymupdf.Page, lines: list[TextLine], font: pymupdf.Font) -> None:
    existing_words = [pymupdf.Rect(word[:4]) * page.rotation_matrix for word in page.get_text("words")]
    for line in lines:
        text = " ".join(line.text.split())
        box = _to_page(line.bbox, page)
        if not text or box.is_empty or _has_text(box, existing_words):
            continue

        font_size = box.height / (font.ascender - font.descender)
        natural_width = font.text_length(text, fontsize=font_size)
        if natural_width <= 0:
            continue

        # Lines are placed as the reader sees the page; a rotated page stores its content turned.
        baseline = pymupdf.Point(box.x0, box.y0 + font.ascender * font_size) * page.derotation_matrix
        stretch = pymupdf.Matrix(box.width / natural_width, 1) * pymupdf.Matrix(page.rotation)
        writer = pymupdf.TextWriter(page.rect)
        writer.append(baseline, text, font=font, fontsize=font_size)
        writer.write_text(page, render_mode=3, morph=(baseline, stretch))


def _to_page(bbox: BoundingBox, page: pymupdf.Page) -> pymupdf.Rect:
    width, height = page.rect.width, page.rect.height
    return pymupdf.Rect(bbox.x1 * width, bbox.y1 * height, bbox.x2 * width, bbox.y2 * height)


def _has_text(box: pymupdf.Rect, words: list[pymupdf.Rect]) -> bool:
    """A page that already carries this line as text must not carry it twice."""
    covered = sum(abs(box & word) for word in words if box.intersects(word))
    return covered > 0.3 * abs(box)
