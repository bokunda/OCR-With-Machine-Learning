from io import BytesIO
import json

from fastapi.testclient import TestClient
from PIL import Image
import pymupdf
import pytest

from app.export.searchable_pdf import build_searchable_pdf
from app.ocr.pdf_renderer import InvalidDocumentError
from app.schemas import BoundingBox, TextLine, TextPage

LATIN = "Đorđe Šćepanović, Čačak, žiro račun"
CYRILLIC = "Ђорђе Шћепановић, Чачак, жиро рачун"
FIRST = BoundingBox(x1=0.1, y1=0.1, x2=0.7, y2=0.13)
SECOND = BoundingBox(x1=0.1, y1=0.5, x2=0.9, y2=0.53)


def _image(fmt: str, size: tuple[int, int] = (1000, 1400), orientation: int | None = None) -> bytes:
    exif = Image.Exif()
    if orientation:
        exif[0x0112] = orientation
    buffer = BytesIO()
    Image.new("RGB", size, "white").save(buffer, fmt, exif=exif)
    return buffer.getvalue()


def _pages(number: int = 1) -> list[TextPage]:
    return [
        TextPage(
            page_number=number,
            lines=[TextLine(text=LATIN, bbox=FIRST), TextLine(text=CYRILLIC, bbox=SECOND)],
        )
    ]


def _assert_line_at(page: pymupdf.Page, text: str, bbox: BoundingBox) -> None:
    hits = page.search_for(text)
    assert len(hits) == 1, page.get_text()
    seen = hits[0] * page.rotation_matrix
    width, height = page.rect.width, page.rect.height
    assert seen.x0 / width == pytest.approx(bbox.x1, abs=0.01)
    assert seen.x1 / width == pytest.approx(bbox.x2, abs=0.01)
    assert seen.y0 / height == pytest.approx(bbox.y1, abs=0.01)
    assert seen.y1 / height == pytest.approx(bbox.y2, abs=0.01)


@pytest.mark.parametrize("fmt", ["PNG", "JPEG", "WEBP", "TIFF"])
def test_image_becomes_pdf_with_text_where_it_was_read(fmt: str):
    pdf = build_searchable_pdf(_image(fmt), f"scan.{fmt.lower()}", _pages())
    with pymupdf.open(stream=pdf) as doc:
        assert doc.page_count == 1
        assert doc[0].get_text().split() == f"{LATIN} {CYRILLIC}".split()
        _assert_line_at(doc[0], LATIN, FIRST)
        _assert_line_at(doc[0], CYRILLIC, SECOND)
    assert len(pdf) < 200_000


def test_photo_taken_sideways_is_stored_upright():
    pdf = build_searchable_pdf(_image("JPEG", (1400, 1000), orientation=6), "photo.jpg", _pages())
    with pymupdf.open(stream=pdf) as doc:
        assert doc[0].rect.height > doc[0].rect.width
        _assert_line_at(doc[0], LATIN, FIRST)


def test_text_is_invisible():
    pdf = build_searchable_pdf(_image("PNG"), "scan.png", _pages())
    with pymupdf.open(stream=pdf) as doc:
        assert doc[0].get_pixmap().is_unicolor


@pytest.mark.parametrize("rotation", [0, 90, 180, 270])
def test_scanned_pdf_page_gets_text_even_when_rotated(rotation: int):
    source = pymupdf.open()
    source.new_page(width=595, height=842).set_rotation(rotation)
    source.new_page()
    pdf = build_searchable_pdf(source.tobytes(), "scan.pdf", _pages())
    with pymupdf.open(stream=pdf) as doc:
        assert doc.page_count == 2
        _assert_line_at(doc[0], LATIN, FIRST)
        _assert_line_at(doc[0], CYRILLIC, SECOND)
        assert doc[1].get_text() == ""


def test_line_the_pdf_already_has_as_text_is_not_doubled():
    source = pymupdf.open()
    page = source.new_page(width=595, height=842)
    page.insert_text((59.5, 107), "Digital heading", fontsize=20)
    hit = page.search_for("Digital heading")[0]
    digital = BoundingBox(x1=hit.x0 / 595, y1=hit.y0 / 842, x2=hit.x1 / 595, y2=hit.y1 / 842)
    lines = [TextLine(text="Digital heading", bbox=digital), TextLine(text=LATIN, bbox=SECOND)]
    pdf = build_searchable_pdf(source.tobytes(), "mixed.pdf", [TextPage(page_number=1, lines=lines)])
    with pymupdf.open(stream=pdf) as doc:
        assert doc[0].get_text().count("Digital heading") == 1
        _assert_line_at(doc[0], LATIN, SECOND)


def test_unreadable_file_is_rejected():
    with pytest.raises(InvalidDocumentError):
        build_searchable_pdf(b"not an image", "scan.png", [])


def test_endpoint_returns_pdf_and_rejects_bad_input():
    from app.api.routes import router
    from fastapi import FastAPI

    app = FastAPI()
    app.include_router(router)
    client = TestClient(app)
    pages = json.dumps([page.model_dump() for page in _pages()])

    ok = client.post("/v1/searchable-pdf", files={"file": ("a.png", _image("PNG")), "pages": ("p.json", pages)})
    assert ok.status_code == 200
    assert ok.headers["content-type"] == "application/pdf"
    assert ok.content.startswith(b"%PDF-")

    bad_file = client.post("/v1/searchable-pdf", files={"file": ("a.png", b"x"), "pages": ("p.json", pages)})
    assert bad_file.status_code == 400
    bad_pages = client.post("/v1/searchable-pdf", files={"file": ("a.png", _image("PNG")), "pages": ("p.json", "{}")})
    assert bad_pages.status_code == 422
