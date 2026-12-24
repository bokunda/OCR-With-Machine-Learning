#!/usr/bin/env python3
"""
GlyphLedger — Live End-to-End Cross-Service Integration Smoke Test.

Boots LIVE `services/ai-engine` (FastAPI/Uvicorn) and LIVE `services/core-api` (.NET 10 Kestrel)
on ephemeral localhost ports with isolated temporary SQLite DB, file storage, and model directories,
then verifies the complete user & ML workflow across both services:
  1. Demo Seed Login (`demo@glyphledger.local` / `Demo1234!`) & pre-seeded "Sample Documents" folder (4 docs)
  2. Multimodal analysis verification on `id-driver-license.png` (face detection, IdCard prediction,
     normalized [0..1] OCR boxes, and authenticated page image retrieval via `?access_token=`)
  3. Fresh multipart document upload (`form-application.jpg`) with OCR lines & extracted fields
  4. Collaborative edit locking (`POST /lock`), line editing (`PUT /lines`), 2nd-user `409 Conflict`
     enforcement, and lock release (`POST /unlock`)
  5. Active Learning confirmation (`POST /confirm-type`), SHA-256 duplicate rejection
     (`deduplicated == True`), explicit model retraining (`POST /api/ml/retrain` -> `v2`),
     and ML evaluation metrics (`macroF1 >= 0.85`, `4x4` confusion matrix)
  6. Markdown document export (`GET /api/documents/{id}/export?format=md`)
  7. Private folders, sharing, and the review queue with measured reading accuracy
  8. Search across documents in either script, corrected fields, and folder export to CSV and Excel
  9. A Serbian invoice: its type, fields, NBS IPS payment code, table in Excel, and a folder's own field
 10. An API key's reach and end, a webhook that must not lead inside, and page corners in a photo
"""

from __future__ import annotations

import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import time
from typing import Any

import httpx
import numpy as np
import pymupdf
import zxingcpp

REPO_ROOT = Path(__file__).resolve().parent.parent
AI_ENGINE_DIR = REPO_ROOT / "services" / "ai-engine"
CORE_API_CSPROJ = REPO_ROOT / "services" / "core-api" / "src" / "GlyphLedger.Api" / "GlyphLedger.Api.csproj"
SAMPLE_DOCS_DIR = REPO_ROOT / "sample-documents"


IPS_PAYMENT = (
    "K:PR|V:01|C:1|R:160000000012345654|N:Primer Knjižara d.o.o.\r\nTestna 1\r\nBeograd|I:RSD12000,00|SF:189|S:Faktura 17/2026"
)


def find_free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        sock.listen(1)
        return int(sock.getsockname()[1])


def wait_for_health(
    url: str,
    name: str,
    proc: subprocess.Popen[Any],
    log_path: Path,
    timeout_sec: float = 120.0,
) -> dict[str, Any]:
    deadline = time.monotonic() + timeout_sec
    last_err = ""
    with httpx.Client(timeout=5.0) as client:
        while time.monotonic() < deadline:
            if proc.poll() is not None:
                log_tail = _read_log_tail(log_path)
                raise RuntimeError(
                    f"{name} exited prematurely with code {proc.returncode}.\n--- {name} log ---\n{log_tail}"
                )
            try:
                resp = client.get(url)
                if resp.status_code == 200:
                    return resp.json()
                last_err = f"HTTP {resp.status_code}: {resp.text[:200]}"
            except Exception as exc:  # noqa: BLE001
                last_err = str(exc)
            time.sleep(0.75)

    log_tail = _read_log_tail(log_path)
    raise TimeoutError(
        f"Timed out waiting for {name} health at {url} ({last_err}).\n--- {name} log ---\n{log_tail}"
    )


def _read_log_tail(log_path: Path, max_chars: int = 4000) -> str:
    if not log_path.exists():
        return "<no log file>"
    text = log_path.read_text(encoding="utf-8", errors="replace")
    return text[-max_chars:] if len(text) > max_chars else text


def terminate_process_tree(proc: subprocess.Popen[Any] | None) -> None:
    if proc is None or proc.poll() is not None:
        return
    try:
        if os.name == "nt":
            subprocess.run(
                ["taskkill", "/F", "/T", "/PID", str(proc.pid)],
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
                check=False,
            )
        else:
            proc.terminate()
        proc.wait(timeout=10)
    except Exception:  # noqa: BLE001
        try:
            proc.kill()
            proc.wait(timeout=5)
        except Exception:  # noqa: BLE001
            pass


def wait_until_read(client: httpx.Client, headers: dict[str, str], document_id: str) -> dict[str, Any]:
    """Documents are read in the background; poll until this one is done."""
    deadline = time.monotonic() + 120
    while time.monotonic() < deadline:
        resp = client.get(f"/api/documents/{document_id}", headers=headers)
        assert resp.status_code == 200, resp.text
        doc = resp.json()
        assert doc["status"] != "Failed", f"{doc['originalFileName']} failed: {doc['errorMessage']}"
        if doc["status"] == "Ready":
            return doc
        time.sleep(0.5)
    raise TimeoutError(f"Document {document_id} was not read in time")


def make_serbian_invoice() -> bytes:
    """An invoice between made-up companies, with a ruled table and a payment code, as a scan without text."""
    with pymupdf.open() as source:
        page = source.new_page()
        writer, font = pymupdf.TextWriter(page.rect), pymupdf.Font("notos")
        texts = [
            (50, 60, "Primer Knjižara d.o.o."), (50, 76, "Testna 1, 11000 Beograd"), (50, 92, "PIB: 100000008"),
            (330, 60, "Kupac: Uzorak Šećerana d.o.o."), (330, 76, "Ogledna 2, 21000 Novi Sad"), (330, 92, "PIB: 100000016"),
            (50, 140, "Faktura broj: 17/2026"), (50, 160, "Datum izdavanja: 03.02.2026."), (50, 176, "Rok plaćanja: 18.02.2026."),
            (50, 192, "Ugovor broj: U-55/2025"),
            (50, 330, "Osnovica: 10.000,00"), (50, 346, "PDV 20%: 2.000,00"), (50, 362, "Ukupno za uplatu: 12.000,00 RSD"),
        ]
        columns = [50, 250, 330, 430, 545]
        rows = [
            ["Naziv", "Količina", "Cena", "Iznos"],
            ["Papir A4", "10", "400,00", "4.000,00"],
            ["Toner crni", "2", "3.000,00", "6.000,00"],
        ]
        for i, row in enumerate(rows):
            texts += [(columns[j] + 5, 234 + i * 22, text) for j, text in enumerate(row)]
        for x, y, text in texts:
            writer.append((x, y), text, font=font, fontsize=11)
        writer.write_text(page)
        for x in columns:
            page.draw_line((x, 218), (x, 284))
        for y in (218, 240, 262, 284):
            page.draw_line((columns[0], y), (columns[-1], y))
        code = np.array(zxingcpp.write_barcode(zxingcpp.BarcodeFormat.QRCode, IPS_PAYMENT, width=400, height=400))
        image = pymupdf.Pixmap(pymupdf.csGRAY, code.shape[1], code.shape[0], code.tobytes(), False)
        page.insert_image(pymupdf.Rect(400, 330, 545, 475), pixmap=image)
        scan = page.get_pixmap(dpi=200).tobytes("png")
    with pymupdf.open() as target:
        page = target.new_page()
        page.insert_image(page.rect, stream=scan)
        return target.tobytes()


def main() -> int:
    print("=== GlyphLedger Live End-to-End Integration Smoke Test ===")

    temp_dir = Path(tempfile.mkdtemp(prefix="glyphledger_e2e_"))
    ai_log_file = None
    api_log_file = None
    ai_proc: subprocess.Popen[Any] | None = None
    api_proc: subprocess.Popen[Any] | None = None

    try:
        models_dir = temp_dir / "models"
        models_dir.mkdir(parents=True, exist_ok=True)
        active_learning_path = temp_dir / "active_learning.jsonl"
        storage_dir = temp_dir / "storage"
        storage_dir.mkdir(parents=True, exist_ok=True)
        sqlite_db_path = temp_dir / "glyphledger_e2e.db"

        ai_port = find_free_port()
        api_port = find_free_port()
        while api_port == ai_port:
            api_port = find_free_port()

        ai_base_url = f"http://127.0.0.1:{ai_port}"
        api_base_url = f"http://127.0.0.1:{api_port}"

        print(f"[0/10] Building .NET 10 Core API before boot...")
        subprocess.run(
            ["dotnet", "build", str(CORE_API_CSPROJ), "-c", "Debug", "--nologo", "-v", "q"],
            cwd=str(REPO_ROOT),
            check=True,
        )

        ai_log_path = temp_dir / "ai-engine.log"
        ai_log_file = ai_log_path.open("w", encoding="utf-8")
        ai_env = {
            **os.environ,
            "AI_ENGINE_MODELS_DIR": str(models_dir),
            "AI_ENGINE_ACTIVE_LEARNING_PATH": str(active_learning_path),
            "PYTHONUNBUFFERED": "1",
        }
        print(f"[0/10] Starting live Python ai-engine on {ai_base_url} ...")
        ai_proc = subprocess.Popen(
            [
                sys.executable,
                "-m",
                "uvicorn",
                "app.main:app",
                "--host",
                "127.0.0.1",
                "--port",
                str(ai_port),
            ],
            cwd=str(AI_ENGINE_DIR),
            env=ai_env,
            stdout=ai_log_file,
            stderr=subprocess.STDOUT,
        )
        ai_health = wait_for_health(f"{ai_base_url}/health", "ai-engine", ai_proc, ai_log_path, timeout_sec=90.0)
        print(
            f"      ai-engine healthy! model_version={ai_health.get('model_version')}, "
            f"ocr_backends={ai_health.get('ocr_backends')}"
        )

        api_log_path = temp_dir / "core-api.log"
        api_log_file = api_log_path.open("w", encoding="utf-8")
        api_env = {
            **os.environ,
            "ASPNETCORE_ENVIRONMENT": "Production",
            "ASPNETCORE_URLS": api_base_url,
            "Database__Provider": "Sqlite",
            "Database__ConnectionString": f"Data Source={sqlite_db_path}",
            "Database__AutoCreate": "true",
            "Storage__RootPath": str(storage_dir),
            "AiEngine__BaseUrl": ai_base_url,
            "DemoSeed__Enabled": "true",
            "DemoSeed__SampleDocumentsPath": str(SAMPLE_DOCS_DIR),
            "Jwt__SigningKey": "GlyphLedger-E2E-Live-Integration-Signing-Key-2026-Secure!",
        }
        print(f"[0/10] Starting live .NET 10 core-api on {api_base_url} (running DemoDataSeeder on 4 samples) ...")
        api_proc = subprocess.Popen(
            [
                "dotnet",
                "run",
                "--no-build",
                "--no-launch-profile",
                "--project",
                str(CORE_API_CSPROJ),
            ],
            cwd=str(REPO_ROOT),
            env=api_env,
            stdout=api_log_file,
            stderr=subprocess.STDOUT,
        )
        api_health = wait_for_health(f"{api_base_url}/health", "core-api", api_proc, api_log_path, timeout_sec=180.0)
        print(f"      core-api healthy! status={api_health.get('status')}")

        with httpx.Client(base_url=api_base_url, timeout=60.0) as client:
            # 1. Login with seeded demo user & inspect pre-seeded folder
            print("[1/10] Verifying demo login and seeded 'Sample Documents' folder...")
            login_resp = client.post(
                "/api/auth/login",
                json={"usernameOrEmail": "demo@glyphledger.local", "password": "Demo1234!"},
            )
            assert login_resp.status_code == 200, f"Login failed: {login_resp.status_code} {login_resp.text}"
            auth_data = login_resp.json()
            demo_token = auth_data["accessToken"]
            demo_headers = {"Authorization": f"Bearer {demo_token}"}

            folders_resp = client.get("/api/folders", headers=demo_headers)
            assert folders_resp.status_code == 200, f"Get folders failed: {folders_resp.text}"
            folders = folders_resp.json()
            sample_folder = next((f for f in folders if f["name"] == "Sample Documents"), None)
            assert sample_folder is not None, f"'Sample Documents' folder missing: {folders}"
            assert sample_folder["documentCount"] == 4, (
                f"Expected 4 seeded documents in 'Sample Documents', got {sample_folder['documentCount']}"
            )
            folder_id = sample_folder["id"]

            folder_docs_resp = client.get(f"/api/folders/{folder_id}/documents", headers=demo_headers)
            assert folder_docs_resp.status_code == 200, folder_docs_resp.text
            seeded_docs = folder_docs_resp.json()
            assert len(seeded_docs) == 4, f"Expected 4 seeded document summaries, got {len(seeded_docs)}"
            seeded_docs = [wait_until_read(client, demo_headers, d["id"]) for d in seeded_docs]
            print(
                "      Seeded documents: "
                + ", ".join(f"{d['originalFileName']} -> {d['predictedType']} ({d['confidence']:.2f})" for d in seeded_docs)
            )

            # 2. Verify multimodal ID card analysis (face detection + IdCard + normalized boxes + page image)
            print("[2/10] Verifying multimodal analysis on seeded id-driver-license.png...")
            id_summary = next((d for d in seeded_docs if d["originalFileName"] == "id-driver-license.png"), None)
            assert id_summary is not None, "id-driver-license.png not found in seeded documents"

            id_detail_resp = client.get(f"/api/documents/{id_summary['id']}", headers=demo_headers)
            assert id_detail_resp.status_code == 200, id_detail_resp.text
            id_detail = id_detail_resp.json()
            assert id_detail["hasFace"] is True, f"Expected hasFace == True on driver license, got {id_detail}"
            assert id_detail["faceCount"] >= 1, f"Expected faceCount >= 1, got {id_detail['faceCount']}"
            assert id_detail["predictedType"] == "IdCard", (
                f"Expected predictedType == 'IdCard', got {id_detail['predictedType']}"
            )
            assert len(id_detail["pages"]) == 1
            id_lines = id_detail["pages"][0]["lines"]
            assert len(id_lines) > 0, "Expected non-empty OCR lines on id-driver-license.png"
            for ln in id_lines:
                assert 0.0 <= ln["x1"] <= 1.0 and 0.0 <= ln["y1"] <= 1.0, f"Unnormalized box start: {ln}"
                assert 0.0 <= ln["x2"] <= 1.0 and 0.0 <= ln["y2"] <= 1.0, f"Unnormalized box end: {ln}"
                assert ln["x2"] >= ln["x1"] and ln["y2"] >= ln["y1"], f"Inverted bounding box: {ln}"

            page_img_resp = client.get(
                f"/api/documents/{id_summary['id']}/pages/1/image",
                params={"access_token": demo_token},
            )
            assert page_img_resp.status_code == 200, f"Page image fetch failed: {page_img_resp.status_code}"
            assert page_img_resp.headers.get("content-type", "").startswith("image/"), (
                f"Unexpected content-type: {page_img_resp.headers.get('content-type')}"
            )
            assert len(page_img_resp.content) > 1024, "Page image bytes unexpectedly small"
            print(
                f"      id-driver-license.png verified: predictedType={id_detail['predictedType']}, "
                f"hasFace={id_detail['hasFace']}, lines={len(id_lines)}, imageBytes={len(page_img_resp.content)}"
            )

            # 3. Upload a fresh document (`sample-documents/form-application.jpg`)
            print("[3/10] Uploading fresh sample-documents/form-application.jpg via POST /api/documents...")
            form_sample_path = SAMPLE_DOCS_DIR / "form-application.jpg"
            duplicate_resp = client.post(
                "/api/documents",
                headers=demo_headers,
                data={"folderId": folder_id, "languageHint": "auto"},
                files=[("files", ("copy.jpg", form_sample_path.read_bytes(), "image/jpeg"))],
            )
            assert duplicate_resp.status_code == 409, f"Expected a duplicate warning, got {duplicate_resp.status_code}"
            assert duplicate_resp.json()["duplicate"]["fileName"] == "form-application.jpg", duplicate_resp.text
            with form_sample_path.open("rb") as f:
                upload_resp = client.post(
                    "/api/documents",
                    headers=demo_headers,
                    data={"folderId": folder_id, "languageHint": "auto", "allowDuplicate": "true"},
                    files=[("files", ("form-application.jpg", f, "image/jpeg"))],
                )
            assert upload_resp.status_code in (200, 201), (
                f"Upload failed: {upload_resp.status_code} {upload_resp.text}"
            )
            uploaded_list = upload_resp.json()
            assert len(uploaded_list) == 1
            uploaded_id = uploaded_list[0]["id"]
            uploaded_doc = wait_until_read(client, demo_headers, uploaded_id)
            uploaded_lines = uploaded_doc["pages"][0]["lines"]
            assert len(uploaded_lines) > 0, "Expected non-empty OCR lines on uploaded form"
            assert isinstance(uploaded_doc["extractedFields"], dict) and len(uploaded_doc["extractedFields"]) > 0, (
                f"Expected structured extractedFields dict, got {uploaded_doc['extractedFields']}"
            )
            print(
                f"      Uploaded doc {uploaded_id}: predictedType={uploaded_doc['predictedType']}, "
                f"lines={len(uploaded_lines)}, extractedFieldKeys={list(uploaded_doc['extractedFields'].keys())}"
            )

            # 4. Lock acquisition, line editing, second-user 409 lock conflict, and unlock
            print("[4/10] Testing collaborative edit lock, line editing, and 2nd-user 409 Conflict...")
            lock_resp = client.post(f"/api/documents/{uploaded_id}/lock", headers=demo_headers)
            assert lock_resp.status_code == 200, f"Lock failed: {lock_resp.status_code} {lock_resp.text}"
            assert lock_resp.json()["isLocked"] is True

            first_line = uploaded_lines[0]
            edited_first_text = f"{first_line['text']} [E2E Verified Form Token 2026]"
            edit_payload = {
                "lines": [
                    {
                        "id": ln["id"],
                        "text": edited_first_text if idx == 0 else ln["text"],
                    }
                    for idx, ln in enumerate(uploaded_lines)
                ]
            }
            edit_resp = client.put(
                f"/api/documents/{uploaded_id}/lines",
                headers=demo_headers,
                json=edit_payload,
            )
            assert edit_resp.status_code == 200, f"Update lines failed: {edit_resp.status_code} {edit_resp.text}"
            edited_doc = edit_resp.json()
            assert edited_doc["pages"][0]["lines"][0]["text"] == edited_first_text

            reg_resp = client.post(
                "/api/auth/register",
                json={
                    "username": "reviewer2",
                    "email": "reviewer2@glyphledger.local",
                    "firstName": "Second",
                    "lastName": "Reviewer",
                    "password": "Reviewer2Password!",
                },
            )
            assert reg_resp.status_code == 200, f"Second user register failed: {reg_resp.text}"
            second_headers = {"Authorization": f"Bearer {reg_resp.json()['accessToken']}"}

            hidden_resp = client.get(f"/api/documents/{uploaded_id}", headers=second_headers)
            assert hidden_resp.status_code == 404, f"Unshared document must be hidden, got {hidden_resp.status_code}"
            share_resp = client.post(
                f"/api/folders/{folder_id}/members", headers=demo_headers, json={"usernameOrEmail": "reviewer2"}
            )
            assert share_resp.status_code == 200, f"Sharing failed: {share_resp.status_code} {share_resp.text}"

            conflict_lock_resp = client.post(f"/api/documents/{uploaded_id}/lock", headers=second_headers)
            assert conflict_lock_resp.status_code == 409, (
                f"Expected 409 Conflict on second user lock attempt, got {conflict_lock_resp.status_code}"
            )
            conflict_edit_resp = client.put(
                f"/api/documents/{uploaded_id}/lines",
                headers=second_headers,
                json=edit_payload,
            )
            assert conflict_edit_resp.status_code == 409, (
                f"Expected 409 Conflict on second user edit attempt, got {conflict_edit_resp.status_code}"
            )

            unlock_resp = client.post(f"/api/documents/{uploaded_id}/unlock", headers=demo_headers)
            assert unlock_resp.status_code == 200, f"Unlock failed: {unlock_resp.status_code} {unlock_resp.text}"
            assert unlock_resp.json()["isLocked"] is False
            print("      Lock acquired, line edit persisted & re-classified, 2nd user blocked with 409, lock released!")

            # 5. Active Learning confirmation, SHA-256 deduplication, model retrain, and metrics check
            print("[5/10] Testing Active Learning confirmation, SHA-256 deduplication, retrain, and ML metrics...")
            metrics_before = client.get("/api/ml/metrics", headers=demo_headers).json()
            version_before = metrics_before["modelVersion"]

            confirm1_resp = client.post(
                f"/api/documents/{uploaded_id}/confirm-type",
                headers=demo_headers,
                json={"confirmedType": "Form"},
            )
            assert confirm1_resp.status_code == 200, f"First confirm-type failed: {confirm1_resp.text}"
            confirm1_data = confirm1_resp.json()
            assert confirm1_data["document"]["isConfirmed"] is True
            assert confirm1_data["document"]["confirmedType"] == "Form"
            assert confirm1_data["activeLearning"]["accepted"] is True
            assert confirm1_data["activeLearning"]["deduplicated"] is False

            confirm2_resp = client.post(
                f"/api/documents/{uploaded_id}/confirm-type",
                headers=demo_headers,
                json={"confirmedType": "Form"},
            )
            assert confirm2_resp.status_code == 200, f"Second confirm-type failed: {confirm2_resp.text}"
            confirm2_data = confirm2_resp.json()
            assert confirm2_data["activeLearning"]["deduplicated"] is True, (
                f"Expected activeLearning.deduplicated == True on repeat submit, got {confirm2_data['activeLearning']}"
            )

            retrain_resp = client.post("/api/ml/retrain", headers=demo_headers)
            assert retrain_resp.status_code == 200, f"Retrain failed: {retrain_resp.status_code} {retrain_resp.text}"
            retrained_metrics = retrain_resp.json()
            assert retrained_metrics["modelVersion"] != version_before, (
                f"Expected new model version after retrain (was {version_before}, got {retrained_metrics['modelVersion']})"
            )

            metrics_resp = client.get("/api/ml/metrics", headers=demo_headers)
            assert metrics_resp.status_code == 200, metrics_resp.text
            metrics = metrics_resp.json()
            assert metrics["macroF1"] >= 0.85, f"Expected macroF1 >= 0.85, got {metrics['macroF1']}"
            cm = metrics["confusionMatrix"]
            assert len(cm) == 4 and all(len(row) == 4 for row in cm), f"Expected 4x4 confusion matrix, got {cm}"
            assert metrics["activeLearningSamples"] == 1, (
                f"Expected activeLearningSamples == 1, got {metrics['activeLearningSamples']}"
            )
            print(
                f"      Active Learning + Retrain verified: {version_before} -> {metrics['modelVersion']}, "
                f"macroF1={metrics['macroF1']:.4f}, accuracy={metrics['accuracy']:.4f}, activeSamples=1 (dedup verified)"
            )

            # 6. Export Markdown
            print("[6/10] Verifying Markdown document export (GET /api/documents/{id}/export?format=md)...")
            export_resp = client.get(
                f"/api/documents/{uploaded_id}/export",
                params={"format": "md"},
                headers=demo_headers,
            )
            assert export_resp.status_code == 200, f"Markdown export failed: {export_resp.status_code}"
            md_body = export_resp.text
            assert "# form-application.jpg" in md_body, f"Unexpected Markdown header: {md_body[:200]}"
            assert "## Metadata" in md_body and "## OCR Text" in md_body
            assert "[E2E Verified Form Token 2026]" in md_body
            print(f"      Markdown export verified ({len(md_body)} chars)!")

            pdf_resp = client.get(f"/api/documents/{uploaded_id}/export", params={"format": "pdf"}, headers=demo_headers)
            assert pdf_resp.status_code == 200, f"PDF export failed: {pdf_resp.status_code} {pdf_resp.text}"
            with pymupdf.open(stream=pdf_resp.content, filetype="pdf") as pdf:
                assert pdf[0].search_for("E2E Verified Form Token 2026"), "The corrected text is not in the PDF"
            print(f"      Searchable PDF verified ({len(pdf_resp.content)} bytes)!")

            # 7. Review queue
            print("[7/10] Checking the least certain line and measuring reading accuracy...")
            queue = client.get("/api/review", headers=demo_headers).json()
            assert queue["total"] > 0 and queue["lines"], "Expected unsure lines in the sample documents"
            confidences = [ln["confidence"] for ln in queue["lines"]]
            assert confidences == sorted(confidences), "The review queue must start with the least certain line"
            assert client.get("/api/review", headers=second_headers).json()["total"] == queue["total"]

            worst = queue["lines"][0]
            check_resp = client.post(
                f"/api/review/{worst['lineId']}", headers=second_headers, json={"text": "Žuta čaša šećera"}
            )
            assert check_resp.status_code == 204, f"Checking a line failed: {check_resp.status_code} {check_resp.text}"
            accuracy = client.get("/api/review/accuracy", headers=demo_headers).json()
            assert accuracy["waitingLines"] == queue["total"] - 1
            assert accuracy["correctedLines"] == 2 and 0 < accuracy["characterAccuracy"] < 1, accuracy
            print(f"      '{worst['text']}' ({worst['confidence']:.2f}) corrected; accuracy so far: {accuracy}")

            # 8. Search, fields and folder export
            print("[8/10] Searching in Cyrillic, correcting a field and exporting the folder...")
            found = client.get("/api/search", headers=demo_headers, params={"q": "жута чаша шећера"}).json()
            assert [r["documentId"] for r in found] == [worst["documentId"]], found
            assert found[0]["matches"][0]["text"] == "Žuta čaša šećera"

            fields = id_detail["extractedFields"]
            field = next(name for name, value in fields.items() if value is None or isinstance(value, str))
            field_resp = client.put(
                f"/api/documents/{id_detail['id']}/fields",
                headers=demo_headers,
                json={"fields": {field: "E2E corrected value"}},
            )
            assert field_resp.status_code == 200, f"Correcting {field} failed: {field_resp.text}"
            csv_resp = client.get(f"/api/folders/{folder_id}/export", headers=demo_headers, params={"format": "csv"})
            csv_text = csv_resp.content.decode("utf-8-sig")
            assert "E2E corrected value" in csv_text and csv_text.count("id-driver-license.png") == 1, csv_text
            xlsx_resp = client.get(f"/api/folders/{folder_id}/export", headers=demo_headers, params={"format": "xlsx"})
            assert xlsx_resp.status_code == 200 and xlsx_resp.content[:2] == b"PK", "Excel export is not a workbook"
            print(f"      Search, field '{field}' and folder exports verified!")

            # 9. Serbian paperwork
            print("[9/10] Reading a Serbian invoice with a payment code and a table...")
            invoice_resp = client.post(
                "/api/documents",
                headers=demo_headers,
                data={"folderId": folder_id, "languageHint": "srp_latn"},
                files=[("files", ("faktura.pdf", make_serbian_invoice(), "application/pdf"))],
            )
            assert invoice_resp.status_code == 201, invoice_resp.text
            invoice = wait_until_read(client, demo_headers, invoice_resp.json()[0]["id"])
            assert not invoice["hasFace"], "A QR code was taken for a face"
            assert invoice["predictedType"] == "Invoice", (invoice["predictedType"], invoice["probabilities"])
            expected = {
                "invoice_number": "17/2026",
                "issue_date": "2026-02-03",
                "due_date": "2026-02-18",
                "net_amount": "10000.00",
                "vat_amount": "2000.00",
                "total_amount": "12000.00",
                "currency": "RSD",
            }
            read = {name: invoice["extractedFields"][name] for name in expected}
            assert read == expected, read
            assert [c["kind"] for c in invoice["codes"]] == ["payment"] and not invoice["codes"][0]["problems"]
            tables = invoice["pages"][0]["tables"]
            assert [(len(t["rows"]), len(t["rows"][0])) for t in tables] == [(3, 4)], tables
            tables_resp = client.get(
                f"/api/documents/{invoice['id']}/export", headers=demo_headers, params={"format": "xlsx"}
            )
            assert tables_resp.status_code == 200 and tables_resp.content[:2] == b"PK", tables_resp.text

            field_resp = client.post(
                f"/api/folders/{folder_id}/fields",
                headers=demo_headers,
                json={"name": "Ugovor", "labels": ["уговор број"], "type": "Text"},
            )
            assert field_resp.status_code == 200, field_resp.text
            custom = client.get(f"/api/documents/{invoice['id']}", headers=demo_headers).json()["customFields"]
            assert [(f["name"], f["value"]) for f in custom] == [("Ugovor", "U-55/2025")], custom
            print(f"      Invoice verified: {read}, table 3x4, custom field {custom[0]['value']}")

            # 10. API keys, webhooks and photos
            print("[10/10] Checking what an API key can do, where a webhook can go, and page corners...")
            assert client.post("/api/account/keys", headers=demo_headers, json={"name": "x"}).status_code == 403
            created = client.post("/api/account/keys", headers=second_headers, json={"name": "E2E"}).json()
            key_headers = {"X-Api-Key": created["key"]}
            assert client.get(f"/api/documents/{invoice['id']}", headers=key_headers).status_code == 200
            assert client.get("/api/account/keys", headers=key_headers).status_code == 401
            assert client.delete(f"/api/account/keys/{created['details']['id']}", headers=second_headers).status_code == 204
            assert client.get("/api/folders", headers=key_headers).status_code == 401

            inside = client.post("/api/account/webhooks", headers=second_headers, json={"url": api_base_url})
            assert inside.status_code == 400 and inside.json()["code"] == "webhook_url_invalid", inside.text

            photo = np.full((800, 600, 3), 40, np.uint8)
            photo[80:720, 60:540] = 240
            jpeg = pymupdf.Pixmap(pymupdf.csRGB, 600, 800, photo.tobytes(), False).tobytes("jpeg")
            corners_resp = client.post(
                "/api/documents/page-corners", headers=second_headers, files={"file": ("photo.jpg", jpeg, "image/jpeg")}
            )
            corners = corners_resp.json()["corners"]
            assert np.abs(np.array(corners) - [[0.1, 0.1], [0.9, 0.1], [0.9, 0.9], [0.1, 0.9]]).max() < 0.02, corners
            print("      API key, webhook address and page corners verified!")

        print("\nALL 10 END-TO-END LIVE INTEGRATION CHECKS PASSED SUCCESSFULLY!")
        return 0

    finally:
        terminate_process_tree(api_proc)
        terminate_process_tree(ai_proc)
        if api_log_file is not None:
            api_log_file.close()
        if ai_log_file is not None:
            ai_log_file.close()
        for _ in range(5):
            try:
                shutil.rmtree(temp_dir)
                break
            except OSError:
                time.sleep(0.5)
        else:
            shutil.rmtree(temp_dir, ignore_errors=True)


if __name__ == "__main__":
    raise SystemExit(main())
