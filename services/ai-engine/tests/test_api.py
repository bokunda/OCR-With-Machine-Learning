import base64
from io import BytesIO
from pathlib import Path

from fastapi.testclient import TestClient
from PIL import Image
import pymupdf as fitz
import pytest

from app.main import create_app

SEED_CSV_PATH = Path(__file__).resolve().parent.parent / "data" / "seed_dataset.csv"
SAMPLE_DIR = Path(__file__).resolve().parents[3] / "sample-documents"


@pytest.fixture()
def client(tmp_path: Path):
    app = create_app(
        seed_csv_path=SEED_CSV_PATH,
        models_dir=tmp_path / "models",
        active_learning_path=tmp_path / "active_learning.jsonl",
    )
    with TestClient(app) as test_client:
        yield test_client


def _make_2_page_pdf() -> bytes:
    doc = fitz.open()
    p1 = doc.new_page(width=595, height=842)
    p1.insert_text((72, 100), "Software Architecture Proposal", fontsize=18)
    p1.insert_text((72, 140), "Prepared for Engineering Leadership", fontsize=12)

    p2 = doc.new_page(width=595, height=842)
    p2.insert_text((72, 100), "Appendix A: Cost Breakdown", fontsize=18)
    p2.insert_text((72, 140), "Infrastructure Total: $4,200", fontsize=12)

    raw = doc.tobytes()
    doc.close()
    return raw


def test_health_endpoint(client: TestClient):
    resp = client.get("/health")
    assert resp.status_code == 200
    data = resp.json()
    assert data["status"] == "ok"
    assert data["model_version"] == "v1"
    assert "rapidocr" in data["ocr_backends"]


def test_analyze_real_id_card_detects_face_and_classifies_id_card(client: TestClient):
    img_bytes = (SAMPLE_DIR / "id-driver-license.png").read_bytes()
    resp = client.post(
        "/v1/analyze",
        files={"file": ("id-driver-license.png", img_bytes, "image/png")},
        data={"language_hint": "auto"},
    )
    assert resp.status_code == 200
    data = resp.json()
    assert data["page_count"] == 1
    assert data["has_face"] is True
    assert data["face_count"] >= 1
    assert data["classification"]["predicted_category"] == "IdCard"
    assert data["ocr_engine_used"] == "rapidocr"
    assert len(data["pages"]) == 1

    page = data["pages"][0]
    assert page["page_number"] == 1
    assert page["rendered_png_base64"] is None
    assert len(page["lines"]) > 0
    assert len(page["faces"]) >= 1
    for line in page["lines"]:
        bbox = line["bbox"]
        assert 0.0 <= bbox["x1"] <= bbox["x2"] <= 1.0
        assert 0.0 <= bbox["y1"] <= bbox["y2"] <= 1.0


def test_analyze_serbian_sample_extracts_lines(client: TestClient):
    img_bytes = (SAMPLE_DIR / "doc-serbian-enzynorm.png").read_bytes()
    resp = client.post(
        "/v1/analyze",
        files={"file": ("doc-serbian-enzynorm.png", img_bytes, "image/png")},
        data={"language_hint": "auto"},
    )
    assert resp.status_code == 200
    data = resp.json()
    assert data["page_count"] == 1
    assert data["has_face"] is False
    assert data["face_count"] == 0
    assert len(data["pages"][0]["lines"]) >= 3
    assert data["full_text"].strip() != ""


def test_analyze_2_page_pdf_populates_rendered_png_base64(client: TestClient):
    pdf_bytes = _make_2_page_pdf()
    resp = client.post(
        "/v1/analyze",
        files={"file": ("proposal.pdf", pdf_bytes, "application/pdf")},
        data={"language_hint": "auto"},
    )
    assert resp.status_code == 200
    data = resp.json()
    assert data["page_count"] == 2
    assert len(data["pages"]) == 2
    for idx, page in enumerate(data["pages"], start=1):
        assert page["page_number"] == idx
        assert page["rendered_png_base64"] is not None
        png_bytes = base64.b64decode(page["rendered_png_base64"])
        assert png_bytes.startswith(b"\x89PNG\r\n\x1a\n")
        assert len(page["lines"]) >= 1


def test_analyze_blank_white_image_returns_200_unknown(client: TestClient):
    buf = BytesIO()
    Image.new("RGB", (600, 400), color=(255, 255, 255)).save(buf, format="PNG")
    resp = client.post(
        "/v1/analyze",
        files={"file": ("blank.png", buf.getvalue(), "image/png")},
        data={"language_hint": "auto"},
    )
    assert resp.status_code == 200
    data = resp.json()
    assert data["page_count"] == 1
    assert data["has_face"] is False
    assert data["pages"][0]["lines"] == []
    assert data["full_text"] == ""
    assert data["classification"]["predicted_category"] == "Unknown"


@pytest.mark.parametrize(
    ("filename", "payload", "mime"),
    [
        ("empty.png", b"", "image/png"),
        ("corrupt.png", b"MZ\x90\x00not_a_png", "image/png"),
        ("corrupt.pdf", b"%PDF-1.4\nbroken", "application/pdf"),
    ],
)
def test_analyze_invalid_uploads_return_400(client: TestClient, filename: str, payload: bytes, mime: str):
    resp = client.post(
        "/v1/analyze",
        files={"file": (filename, payload, mime)},
        data={"language_hint": "auto"},
    )
    assert resp.status_code == 400
    body = resp.json()
    assert "detail" in body and len(body["detail"]) > 0


def test_analyze_encrypted_pdf_returns_400(client: TestClient):
    doc = fitz.open()
    doc.new_page().insert_text((72, 100), "Secret")
    raw = doc.tobytes(encryption=fitz.PDF_ENCRYPT_AES_256, owner_pw="owner", user_pw="user")
    doc.close()

    resp = client.post("/v1/analyze", files={"file": ("secret.pdf", raw, "application/pdf")})
    assert resp.status_code == 400
    assert "encrypted" in resp.json()["detail"]


def test_analyze_decompression_bomb_returns_400(
    client: TestClient,
    monkeypatch: pytest.MonkeyPatch,
):
    buf = BytesIO()
    Image.new("RGB", (100, 100), color=(255, 255, 255)).save(buf, format="PNG")
    monkeypatch.setattr(Image, "MAX_IMAGE_PIXELS", 10)
    resp = client.post(
        "/v1/analyze",
        files={"file": ("bomb.png", buf.getvalue(), "image/png")},
        data={"language_hint": "auto"},
    )
    assert resp.status_code == 400
    body = resp.json()
    assert "detail" in body and len(body["detail"]) > 0


def test_classify_active_learning_train_and_metrics_endpoints(client: TestClient):
    # /v1/classify
    classify_resp = client.post(
        "/v1/classify",
        json={
            "text": (
                "Rental Application Form\n"
                "Applicant Name: John Smith\n"
                "Email: john@example.com\n"
                "Phone: +1-555-321-7654\n"
                "Monthly Income: $5,400\n"
                "Website: https://portal.example.com"
            ),
            "lines": [
                "Rental Application Form",
                "Applicant Name: John Smith",
                "Email: john@example.com",
                "Phone: +1-555-321-7654",
                "Monthly Income: $5,400",
                "Website: https://portal.example.com",
            ],
            "has_face": False,
        },
    )
    assert classify_resp.status_code == 200
    classify_data = classify_resp.json()
    assert classify_data["classification"]["predicted_category"] == "Form"
    kv_keys = [item["key"] for item in classify_data["extracted_fields"]["key_value_pairs"]]
    assert "https" not in kv_keys
    assert "Website" in kv_keys

    # A confirmed type decides which fields are read, and places tell columns apart.
    def placed(text: str, x: float, y: float) -> dict:
        return {"text": text, "bbox": {"x1": x, "y1": y, "x2": x + 0.2, "y2": y + 0.02}}

    invoice_lines = [placed("Datum izdavanja:", 0.1, 0.1), placed("Rok plaćanja:", 0.5, 0.1)]
    invoice_lines += [placed("01.02.2026.", 0.1, 0.125), placed("15.02.2026.", 0.5, 0.125)]
    invoice_resp = client.post(
        "/v1/classify",
        json={
            "text": "\n".join(line["text"] for line in invoice_lines),
            "pages": [{"page_number": 1, "lines": invoice_lines}],
            "category": "Invoice",
        },
    )
    invoice_fields = invoice_resp.json()["extracted_fields"]
    assert (invoice_fields["issue_date"], invoice_fields["due_date"]) == ("2026-02-01", "2026-02-15")
    assert client.post("/v1/classify", json={"text": "x", "category": "Unknown"}).status_code == 422

    # /v1/active-learning/samples (accept + deduplicate)
    sample_payload = {
        "text": "Official identity card republic austria surname mustermann given name max dob 01.02.1985",
        "category": "IdCard",
        "has_face": True,
        "auto_retrain": False,
    }
    al_resp1 = client.post("/v1/active-learning/samples", json=sample_payload)
    assert al_resp1.status_code == 200
    al1 = al_resp1.json()
    assert al1["accepted"] is True
    assert al1["deduplicated"] is False
    assert al1["total_active_samples"] == 1
    assert al1["retrained"] is False

    al_resp2 = client.post("/v1/active-learning/samples", json=sample_payload)
    assert al_resp2.status_code == 200
    al2 = al_resp2.json()
    assert al2["accepted"] is False
    assert al2["deduplicated"] is True
    assert al2["total_active_samples"] == 1

    # /v1/train
    train_resp = client.post("/v1/train")
    assert train_resp.status_code == 200
    train_data = train_resp.json()
    assert train_data["model_version"] == "v2"
    assert train_data["total_samples"] == 512
    assert train_data["active_learning_samples"] == 1
    assert len(train_data["history"]) == 2

    # /v1/metrics
    metrics_resp = client.get("/v1/metrics")
    assert metrics_resp.status_code == 200
    metrics_data = metrics_resp.json()
    assert metrics_data["model_version"] == "v2"
    assert metrics_data["macro_f1"] >= 0.85
    assert len(metrics_data["confusion_matrix"]) == 4


def test_active_learning_samples_can_be_removed_by_source(client: TestClient):
    sample = {"text": "a visitor confirmed this text", "category": "Form", "source": "demo"}
    assert client.post("/v1/active-learning/samples", json=sample).json()["accepted"] is True

    response = client.delete("/v1/active-learning/samples", params={"source": "demo"})
    assert response.status_code == 200
    assert response.json()["active_learning_samples"] == 0
    assert client.delete("/v1/active-learning/samples").status_code == 422


def test_page_corners_endpoint(client: TestClient):
    photo = Image.new("RGB", (600, 800), (40, 40, 40))
    photo.paste((240, 240, 240), (60, 80, 540, 720))
    buffer = BytesIO()
    photo.save(buffer, format="JPEG")
    response = client.post("/v1/page-corners", files={"file": ("photo.jpg", buffer.getvalue(), "image/jpeg")})
    assert response.status_code == 200
    corners = response.json()["corners"]
    assert corners[0] == pytest.approx([0.1, 0.1], abs=0.02)
    assert corners[2] == pytest.approx([0.9, 0.9], abs=0.02)

    assert client.post("/v1/page-corners", files={"file": ("a.pdf", _make_2_page_pdf())}).status_code == 400
