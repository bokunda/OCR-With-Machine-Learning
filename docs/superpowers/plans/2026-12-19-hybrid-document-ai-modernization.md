# Hybrid Document AI Platform Modernization Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Transform the legacy 2018 monolithic `OCRInovatec` repository into a tested, Dockerized 2026 polyglot Document AI platform (.NET 9 Clean Architecture API + SignalR, Python 3.11 FastAPI OCR/Vision/ML/Active-Learning microservice, and React 19 + TypeScript Document Studio UI) while preserving the 2018 history on `legacy-2018`.

**Architecture:** Three decoupled services in a clean monorepo: `services/ai-engine` (FastAPI handling PyMuPDF PDF rendering, OpenCV preprocessing & face detection, RapidOCR/Tesseract multilingual OCR, cached `TfidfVectorizer + CalibratedClassifierCV(LinearSVC)` classification with Active Learning versioning, and key-value extraction), `services/core-api` (.NET 9 Clean Architecture managing JWT/Refresh auth, EF Core PostgreSQL/SQLite persistence, magic-byte validated storage, AI orchestration, and SignalR real-time document locking), and `web` (React 19 + TypeScript + Vite + Tailwind CSS split-screen Document Studio and ML Analytics dashboard).

**Tech Stack:** .NET 9 (`net9.0`), ASP.NET Core Web API, EF Core 9 (PostgreSQL + SQLite), SignalR, xUnit; Python 3.11+ (`uv`), FastAPI, scikit-learn, OpenCV (`opencv-python-headless`), RapidOCR (`rapidocr-onnxruntime`), PyMuPDF (`fitz`), pytesseract, pytest; React 19, TypeScript, Vite, Tailwind CSS v4, `@microsoft/signalr`, Vitest; Docker Compose, Nginx, GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-19-hybrid-document-ai-modernization-design.md`

## Global Constraints

- Legacy `master` commit (`1053b81`) MUST remain untouched on branch `legacy-2018`; all modernization commits land on branch `feat/modernize-2026` before final branch integration.
- Zero external paid API keys required: 100% of OCR, face detection, classification, active learning, and field extraction runs locally on CPU.
- All external REST and SignalR JSON payloads between `web` and `services/core-api` use `camelCase`; internal HTTP JSON payloads between `services/core-api` and `services/ai-engine` use `snake_case`.
- Canonical document categories across all three services are exact string values: `"Unknown"`, `"IdCard"`, `"Document"`, `"Form"` (mapped from legacy seed CSV integer labels `1 -> "IdCard"`, `2 -> "Document"`, `3 -> "Form"`).
- All bounding boxes (`OcrLine` and `FaceBox`) across Python AI, .NET DB, and React SVG overlay use normalized `[0.0 .. 1.0]` float coordinates `(x1, y1, x2, y2)` relative to page width and height.
- File uploads are strictly capped at `20 MB` (`20_971_520` bytes), validated by both extension whitelist (`.png`, `.jpg`, `.jpeg`, `.webp`, `.tiff`, `.tif`, `.pdf`) and magic-byte file signatures, and stored outside webroot under random `Guid` filenames.
- No state-mutating operations on HTTP `GET`; all non-auth `/api/*` endpoints require JWT Bearer authentication (`[Authorize]`), plus SignalR/page-image token support.

## Review Focus

1. **Spoofed or corrupt binary uploads (e.g., an `.exe` or text file renamed to `.png` or a corrupt/0-byte `.pdf`):** `.NET` upload validation must reject invalid magic bytes with `400 Bad Request`, and Python `/v1/analyze` must return `400` (not `500`) on unreadable/encrypted/0-byte images or PDFs (pinned in Task 3 & Task 5 tests).
2. **Blank or no-text images (e.g., scenery photo `Unknown 1.jpeg` with 0 OCR lines):** OCR returns empty `lines: []` without crashing on null iterators, classifier returns `"Unknown"` (or face-informed score without division-by-zero), and UI renders cleanly (pinned in Task 2 & Task 3 tests).
3. **Concurrent edit lock conflicts and abrupt browser tab disconnect:** User B attempting `PUT /api/documents/{id}/lines` while User A holds the lock receives `409 Conflict`, and disconnecting User A's SignalR connection immediately releases the lock (pinned in Task 5 tests).
4. **HTML/script payloads inside filenames or OCR text lines (e.g., `<script>alert(1)</script>` or `<span style=...>`):** Hovering/editing lines in React Document Studio must never mutate line text with highlight markup or execute raw HTML (pinned in Task 5 & Task 6 tests).
5. **Duplicate Active Learning submissions & 2018 currency-number token fusion (`$100`, `€50`):** Submitting the same document text twice to `/v1/active-learning/samples` must return `deduplicated: true` without adding a duplicate row, and `$100` normalizes to `"dollar number"` rather than `"dollarnumber"` (pinned in Task 2 tests).

---

### Task 1: Preserve `legacy-2018`, Curate Seed Dataset & Clean Monorepo Root

**Files:**
- Create: `.gitignore`
- Create: `scripts/prepare_seed_dataset.py`
- Create: `services/ai-engine/data/seed_dataset.csv`
- Create: `sample-documents/id-driver-license.png`
- Create: `sample-documents/form-application.jpg`
- Create: `sample-documents/doc-article.jpg`
- Create: `sample-documents/doc-serbian-enzynorm.png`
- Delete (on `feat/modernize-2026` only): `OCRInovatec/**`, `packages/**`, `.vs/**`, `emgu dlls.zip`, `IISExpress dlls.zip`, `DatabaseConfig.txt`, `OCRInovatec.sln`, plus untracked `IISExpress dlls/` and `emgu dlls/`

**Interfaces:**
- Produces:
  - Branch `legacy-2018` pointing to commit `1053b81`
  - Active branch `feat/modernize-2026`
  - `services/ai-engine/data/seed_dataset.csv` with UTF-8 header `text,label,category` where `label` in `{1,2,3}` and `category` in `{"IdCard","Document","Form"}`, zero duplicate `text` rows
  - Four curated sample images in `sample-documents/`

- [ ] **Step 1: Create `legacy-2018` at `1053b81` and switch to `feat/modernize-2026`**

Run:
```powershell
git branch legacy-2018 1053b81
git checkout -b feat/modernize-2026
```
Expected: `git rev-parse legacy-2018` matches `git rev-parse 1053b81`, current branch is `feat/modernize-2026`.

- [ ] **Step 2: Copy the 4 curated sample images and write `scripts/prepare_seed_dataset.py` to clean `OCRInovatec/Data/data_train.csv`**

Copy:
- `OCRInovatec/Data/ImagesForTest/Driver Licence 1.png` → `sample-documents/id-driver-license.png`
- `OCRInovatec/Data/ImagesForTest/Form 1.jpg` → `sample-documents/form-application.jpg`
- `OCRInovatec/Data/ImagesForTest/Doc 1.jpg` → `sample-documents/doc-article.jpg`
- `OCRInovatec/Uploads/default_enzynorm.png` → `sample-documents/doc-serbian-enzynorm.png`

Implement `scripts/prepare_seed_dataset.py` reading `OCRInovatec/Data/data_train.csv`, stripping whitespace, fixing fused `"dollarnumber"` / `"euronumber"` tokens into `"dollar number"` / `"euro number"`, deduplicating by normalized `text` (keeping majority label on conflict), mapping `{ "1": "IdCard", "2": "Document", "3": "Form" }`, writing `services/ai-engine/data/seed_dataset.csv` (`text,label,category`), and asserting `430 <= row_count <= 460` and `0` duplicate `text` values.

- [ ] **Step 3: Run `scripts/prepare_seed_dataset.py` and verify output**

Run: `python scripts/prepare_seed_dataset.py`
Expected: Prints deduplicated row count (~445) and class breakdown with 0 duplicates.

- [ ] **Step 4: Write `.gitignore` and remove all legacy tracked/untracked binaries and folders**

`.gitignore` must ignore: `.superpowers/`, `.vs/`, `bin/`, `obj/`, `packages/`, `node_modules/`, `dist/`, `.venv/`, `__pycache__/`, `.pytest_cache/`, `*.db`, `*.db-shm`, `*.db-wal`, `services/core-api/storage/`, `services/ai-engine/data/models/*.joblib`, `services/ai-engine/data/models/*.json`, `services/ai-engine/data/active_learning.jsonl`.

Remove legacy paths (`git rm -rf OCRInovatec packages .vs "emgu dlls.zip" "IISExpress dlls.zip" DatabaseConfig.txt OCRInovatec.sln` and remove untracked `"IISExpress dlls"` and `"emgu dlls"` directories). Verify `docs/` and `sample-documents/` and `services/ai-engine/data/seed_dataset.csv` remain intact.

- [ ] **Step 5: Verify clean working tree size and branch preservation, then commit**

Run:
```powershell
git add .gitignore scripts/prepare_seed_dataset.py sample-documents services/ai-engine/data/seed_dataset.csv docs/
git commit -m "chore: preserve legacy-2018 branch and clean monorepo foundation"
```
Expected: `git status --short` is empty (except git-ignored `.superpowers/` if present) and `git rev-parse legacy-2018` still equals `1053b81`.

---

### Task 2: Python AI Engine — Normalizer, Multimodal Classifier, Active Learning & Field Extractor

**Files:**
- Create: `services/ai-engine/pyproject.toml`
- Create: `services/ai-engine/app/__init__.py`
- Create: `services/ai-engine/app/schemas.py`
- Create: `services/ai-engine/app/ml/__init__.py`
- Create: `services/ai-engine/app/ml/normalizer.py`
- Create: `services/ai-engine/app/ml/classifier.py`
- Create: `services/ai-engine/app/extraction/__init__.py`
- Create: `services/ai-engine/app/extraction/extractor.py`
- Test: `services/ai-engine/tests/test_normalizer.py`
- Test: `services/ai-engine/tests/test_classifier.py`
- Test: `services/ai-engine/tests/test_extractor.py`

**Interfaces:**
- Consumes: `services/ai-engine/data/seed_dataset.csv` (`text,label,category`)
- Produces:
  - `normalize_text(raw_text: str) -> str` in `app/ml/normalizer.py`
  - `ClassificationResult` Pydantic model: `predicted_category: Literal["Unknown", "IdCard", "Document", "Form"]`, `confidence: float`, `probabilities: dict[str, float]`, `model_version: str`, `explainability: ExplainabilityInfo` (`top_tokens: list[str]`, `signals: list[str]`)
  - `DocumentClassifier` in `app/ml/classifier.py`:
    - `train_and_evaluate() -> ModelMetrics` (`model_version: str`, `total_samples: int`, `seed_samples: int`, `active_learning_samples: int`, `class_counts: dict[str, int]`, `accuracy: float`, `macro_f1: float`, `per_class: dict[str, ClassMetric]`, `confusion_matrix: list[list[int]]`, `trained_at_utc: str`)
    - `predict(raw_text: str, has_face: bool = False, line_count: int = 0, kv_line_ratio: float = 0.0) -> ClassificationResult`
    - `add_active_learning_sample(raw_text: str, category: Literal["IdCard", "Document", "Form"], has_face: bool = False) -> ActiveLearningSampleResult` (`accepted: bool`, `deduplicated: bool`, `content_hash: str`, `total_active_samples: int`, `retrained: bool`, `model_version: str`)
    - `get_metrics() -> ModelMetrics`
  - `extract_fields(category: str, full_text: str, lines: list[str]) -> dict[str, Any]` in `app/extraction/extractor.py`

- [ ] **Step 1: Initialize `services/ai-engine/pyproject.toml` and install dependencies via `uv`**

Configure `pyproject.toml` (`requires-python = ">=3.10"`, dependencies: `fastapi>=0.115`, `uvicorn[standard]>=0.30`, `python-multipart>=0.0.9`, `pydantic>=2.8`, `scikit-learn>=1.5`, `joblib>=1.4`, `numpy>=1.26`, `opencv-python-headless>=4.10`, `pymupdf>=1.24`, `rapidocr-onnxruntime>=1.3`, `pytesseract>=0.3.13`, `pillow>=10.4`; dev dependencies: `pytest>=8.3`, `pytest-asyncio>=0.24`, `httpx>=0.27`).
Run: `uv sync` inside `services/ai-engine`.

- [ ] **Step 2: Write failing tests in `tests/test_normalizer.py`, `tests/test_classifier.py`, and `tests/test_extractor.py`**

Include tests verifying:
1. `normalize_text("Pay $100 or €50 to user123@test.com at https://example.org/p1!")` contains `"dollar number"`, `"euro number"`, `"emailaddr"`, `"httpaddr"`, and does NOT contain `"dollarnumber"`.
2. `normalize_text("Lična karta ČĆŽŠĐ Лична карта 12345")` preserves Serbian Latin diacritics and Cyrillic words while replacing `12345` with `number`.
3. `DocumentClassifier` trained on `seed_dataset.csv` achieves `metrics.macro_f1 >= 0.85`, returns probabilities summing to `1.0 ± 1e-5`, boosts `"IdCard"` probability when `has_face=True` on short ID-like text, returns `"Unknown"` on empty string `""` without error, and deduplicates identical `add_active_learning_sample` calls (`first.accepted is True`, `second.deduplicated is True`).
4. `extract_fields("IdCard", ...)` extracts `full_name`, `document_number`, `date_of_birth`, `expiry_date`; `extract_fields("Form", ...)` extracts `emails`, `dates`, `monetary_amounts`, and `key_value_pairs` from `Label: Value` lines; `extract_fields("Document", ...)` extracts `title_guess`, `word_count`, `top_keywords`.

- [ ] **Step 3: Run pytest to verify RED state**

Run: `uv run pytest -v` (in `services/ai-engine`)
Expected: FAIL (`ModuleNotFoundError` / missing implementations).

- [ ] **Step 4: Implement `schemas.py`, `normalizer.py`, `classifier.py`, and `extractor.py`**

Use `TfidfVectorizer(ngram_range=(1, 2), sublinear_tf=True, max_features=12000)` + `CalibratedClassifierCV(LinearSVC(class_weight="balanced", C=1.0), cv=5)`. For explainability, inspect fitted `LinearSVC` `coef_` dot-product against the sample's TF-IDF vector across folds to extract top 5 positive tokens for the winning class. Persist models to customizable `models_dir` and active samples to `active_learning_path` (so tests use `tmp_path` cleanly). Auto-retrain when `total_active_samples % 5 == 0` (or when `retrain_now=True`).

- [ ] **Step 5: Run pytest to verify GREEN state and commit**

Run: `uv run pytest -v` (in `services/ai-engine`)
Expected: All tests PASS with pristine output.
Commit: `feat(ai-engine): add text normalizer, multimodal SVM classifier, active learning, and field extractor`

---

### Task 3: Python AI Engine — OpenCV Vision, PDF/Multilingual OCR & FastAPI Endpoints

**Files:**
- Create: `services/ai-engine/app/vision/__init__.py`
- Create: `services/ai-engine/app/vision/preprocess.py`
- Create: `services/ai-engine/app/vision/face_detector.py`
- Create: `services/ai-engine/app/ocr/__init__.py`
- Create: `services/ai-engine/app/ocr/pdf_renderer.py`
- Create: `services/ai-engine/app/ocr/engine.py`
- Create: `services/ai-engine/app/api/__init__.py`
- Create: `services/ai-engine/app/api/routes.py`
- Create: `services/ai-engine/app/main.py`
- Modify: `services/ai-engine/app/schemas.py`
- Test: `services/ai-engine/tests/test_vision_and_ocr.py`
- Test: `services/ai-engine/tests/test_api.py`

**Interfaces:**
- Consumes: `DocumentClassifier`, `normalize_text`, `extract_fields` from Task 2; sample images in `../../sample-documents/`
- Produces FastAPI HTTP contract (`snake_case` JSON):
  - `GET /health` → `{ "status": "ok", "model_version": "v1", "ocr_backends": ["rapidocr", ...] }`
  - `POST /v1/analyze` (`multipart/form-data`: `file`, `language_hint: str = "auto"`) → `AnalyzeResponse`:
    - `page_count: int`
    - `pages: list[PageAnalysis]` (`page_number: int`, `width: int`, `height: int`, `rendered_png_base64: str | None` [populated when input is PDF or TIFF so `.NET` stores ready-to-serve page PNGs!], `lines: list[OcrLineDto]` where `OcrLineDto = { line_index: int, text: str, confidence: float, bbox: BoundingBox }`, `faces: list[BoundingBox]`)
    - `full_text: str`
    - `has_face: bool`, `face_count: int`
    - `classification: ClassificationResult`
    - `extracted_fields: dict[str, Any]`
    - `ocr_engine_used: str`
  - `POST /v1/classify` (`{ "text": str, "lines": list[str], "has_face": bool }`) → `{ "classification": ClassificationResult, "extracted_fields": dict[str, Any] }`
  - `POST /v1/active-learning/samples` (`{ "text": str, "category": "IdCard"|"Document"|"Form", "has_face": bool, "auto_retrain": bool }`) → `ActiveLearningSampleResult`
  - `POST /v1/train` → `ModelMetrics`
  - `GET /v1/metrics` → `ModelMetrics`
  - where `BoundingBox = { "x1": float, "y1": float, "x2": float, "y2": float }` clamped to `[0.0, 1.0]`.

- [ ] **Step 1: Write failing tests in `tests/test_vision_and_ocr.py` and `tests/test_api.py`**

Include tests verifying:
1. Analyzing `sample-documents/id-driver-license.png` via `POST /v1/analyze` returns `200`, `has_face == True`, `len(pages[0].lines) > 3`, all bbox coords in `[0.0, 1.0]`, and `classification.predicted_category == "IdCard"`.
2. Analyzing `sample-documents/doc-serbian-enzynorm.png` returns `200` with non-empty recognized text lines.
3. Dynamically generated 2-page PDF (created via `fitz.open()` in test) uploaded to `POST /v1/analyze` returns `page_count == 2`, `rendered_png_base64` non-empty on both pages, and extracted OCR text from both pages.
4. Blank solid-white PNG returns `200` with `lines == []` and `classification.predicted_category == "Unknown"`.
5. Corrupt/0-byte/invalid binary file uploaded to `POST /v1/analyze` returns `400` with clean JSON `detail` message (never `500`).
6. `GET /v1/metrics`, `POST /v1/classify`, `POST /v1/active-learning/samples`, and `POST /v1/train` work end-to-end via `fastapi.testclient.TestClient`.

- [ ] **Step 2: Run pytest to verify RED state**

Run: `uv run pytest tests/test_vision_and_ocr.py tests/test_api.py -v`
Expected: FAIL.

- [ ] **Step 3: Implement OpenCV preprocessing, face detection, PDF renderer, dual OCR engine, and FastAPI app**

- In `face_detector.py`: Use OpenCV Haar frontalface (`cv2.data.haarcascades + "haarcascade_frontalface_default.xml"` + `"haarcascade_frontalface_alt2.xml"` with `minNeighbors=5, minSize=(36, 36)` and aspect-ratio check) returning normalized `[x1, y1, x2, y2]` boxes.
- In `pdf_renderer.py`: Render up to 10 pages at 200 DPI via `fitz`; raise `InvalidDocumentError` (mapped to HTTP `400`) on empty, encrypted, or corrupt PDFs/images.
- In `engine.py`: Use singleton `RapidOCR()` instance by default; when `shutil.which("tesseract")` exists and `language_hint` is `"srp"` or `"multilingual"`, use `pytesseract.image_to_data` (`lang="srp+srp_latn+eng"`), grouping words by `(block_num, par_num, line_num)` into line bounding boxes normalized to `[0..1]`; fallback cleanly to `RapidOCR` whenever `tesseract` is not installed.
- In `main.py`: Lifespan initializes `DocumentClassifier` (loading existing latest `model_v{N}.joblib` or training `v1` from `seed_dataset.csv` on first boot) and singleton `OcrEngine`.

- [ ] **Step 4: Run full Python test suite to verify GREEN state and commit**

Run: `uv run pytest -v` (in `services/ai-engine`)
Expected: All tests PASS with 0 errors.
Commit: `feat(ai-engine): add OpenCV face detection, PyMuPDF/RapidOCR pipeline, and FastAPI endpoints`

---

### Task 4: .NET 9 Core Backend — Clean Architecture, Dual-DB EF Core & JWT Authentication

**Files:**
- Create: `services/core-api/DocuMind.sln`
- Create: `services/core-api/src/DocuMind.Domain/DocuMind.Domain.csproj`
- Create: `services/core-api/src/DocuMind.Domain/Entities/*.cs` (`User.cs`, `VirtualFolder.cs`, `Document.cs`, `DocumentPage.cs`, `OcrLine.cs`, `RefreshToken.cs`, `Enums.cs`)
- Create: `services/core-api/src/DocuMind.Application/DocuMind.Application.csproj`
- Create: `services/core-api/src/DocuMind.Application/DTOs/*.cs` (`AuthDtos.cs`, `FolderDtos.cs`, `DocumentDtos.cs`, `MlDtos.cs`)
- Create: `services/core-api/src/DocuMind.Application/Interfaces/*.cs` (`IAppDbContext.cs`, `ITokenService.cs`, `IFileStorageService.cs`, `IAiEngineClient.cs`, `IDocumentLockTracker.cs`)
- Create: `services/core-api/src/DocuMind.Infrastructure/DocuMind.Infrastructure.csproj`
- Create: `services/core-api/src/DocuMind.Infrastructure/Persistence/DocuMindDbContext.cs`
- Create: `services/core-api/src/DocuMind.Infrastructure/Auth/JwtTokenService.cs`
- Create: `services/core-api/src/DocuMind.Api/DocuMind.Api.csproj`
- Create: `services/core-api/src/DocuMind.Api/Controllers/AuthController.cs`
- Create: `services/core-api/src/DocuMind.Api/Controllers/FoldersController.cs`
- Create: `services/core-api/src/DocuMind.Api/Program.cs`
- Create: `services/core-api/src/DocuMind.Api/appsettings.json`
- Create: `services/core-api/tests/DocuMind.Tests/DocuMind.Tests.csproj`
- Test: `services/core-api/tests/DocuMind.Tests/AuthAndFoldersTests.cs`

**Interfaces:**
- Produces `.NET 9` REST endpoints (`camelCase` JSON):
  - `GET /health` → `{ status: "ok" }`
  - `POST /api/auth/register` (`{ username, email, firstName, lastName, password }`) → `AuthResponse` (`{ accessToken, refreshToken, expiresAtUtc, user: { id, username, email, firstName, lastName } }`)
  - `POST /api/auth/login` (`{ usernameOrEmail, password }`) → `AuthResponse`
  - `POST /api/auth/refresh` (`{ refreshToken }`) → `AuthResponse`
  - `POST /api/auth/logout` (`{ refreshToken }`) → `204 No Content`
  - `GET /api/auth/me` → `UserDto`
  - `GET /api/folders` → `IReadOnlyList<FolderDto>` (`{ id, name, slug, documentCount, createdByUsername, createdAtUtc }`)
  - `POST /api/folders` (`{ name }`) → `201 Created` `FolderDto`
  - `DELETE /api/folders/{id:guid}` → `204 No Content`
- Supports JWT token via `Authorization: Bearer <token>` AND `?access_token=<token>` on `/hubs/documents` and `/api/documents/*/pages/*/image` (so browser `<img>` tags and SignalR WebSockets authenticate cleanly without leaking public endpoints).

- [ ] **Step 1: Scaffold `DocuMind.sln` and 5 `.csproj` files targeting `net9.0`**

Add NuGet packages:
- `DocuMind.Infrastructure`: `Microsoft.EntityFrameworkCore` (`9.0.*`), `Microsoft.EntityFrameworkCore.Sqlite` (`9.0.*`), `Npgsql.EntityFrameworkCore.PostgreSQL` (`9.0.*`), `Microsoft.AspNetCore.Identity` / `Microsoft.Extensions.Identity.Core`, `System.IdentityModel.Tokens.Jwt`.
- `DocuMind.Api`: `Microsoft.AspNetCore.Authentication.JwtBearer` (`9.0.*`), `Microsoft.AspNetCore.OpenApi` (`9.0.*`).
- `DocuMind.Tests`: `Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio`, `Microsoft.AspNetCore.Mvc.Testing` (`9.0.*`).

- [ ] **Step 2: Write failing integration tests in `AuthAndFoldersTests.cs`**

Verify:
1. Unauthenticated `GET /api/folders` returns `401 Unauthorized`.
2. `POST /api/auth/register` hashes password (stored `User.PasswordHash != rawPassword`), returns JWT + refresh token, and duplicate username/email returns `409 Conflict`.
3. `POST /api/auth/login` succeeds with valid credentials, returns `401` on wrong password, and `POST /api/auth/refresh` rotates refresh token and revokes the used token.
4. Authenticated `POST /api/folders`, `GET /api/folders`, and `DELETE /api/folders/{id}` create, list, and remove virtual folders cleanly (rejecting empty or path-traversal names like `../etc`).

- [ ] **Step 3: Run `dotnet test` to verify RED state**

Run: `dotnet test services/core-api/DocuMind.sln`
Expected: FAIL.

- [ ] **Step 4: Implement Domain entities, `DocuMindDbContext` (SQLite/PostgreSQL switch), `JwtTokenService`, `AuthController`, `FoldersController`, and `Program.cs`**

Ensure `Program.cs` exposes `public partial class Program { }` for `WebApplicationFactory<Program>` and calls `db.Database.EnsureCreatedAsync()` on startup when configured (works seamlessly across both SQLite and PostgreSQL without provider-specific migration conflicts). Configure `JsonStringEnumConverter` so enums serialize as `"Unknown" | "IdCard" | "Document" | "Form"`.

- [ ] **Step 5: Run `dotnet test` to verify GREEN state and commit**

Run: `dotnet test services/core-api/DocuMind.sln`
Expected: All tests PASS with 0 warnings/errors.
Commit: `feat(core-api): scaffold .NET 9 Clean Architecture, dual-provider EF Core, JWT auth, and virtual folders`

---

### Task 5: .NET 9 Core Backend — Document Pipeline, AI Integration, SignalR Live Locking, Export & Seeder

**Files:**
- Create: `services/core-api/src/DocuMind.Infrastructure/Storage/FileSignatureValidator.cs`
- Create: `services/core-api/src/DocuMind.Infrastructure/Storage/LocalFileStorageService.cs`
- Create: `services/core-api/src/DocuMind.Infrastructure/Ai/AiEngineHttpClient.cs`
- Create: `services/core-api/src/DocuMind.Infrastructure/Collaboration/InMemoryDocumentLockTracker.cs`
- Create: `services/core-api/src/DocuMind.Infrastructure/Seeding/DemoDataSeeder.cs`
- Create: `services/core-api/src/DocuMind.Api/Controllers/DocumentsController.cs`
- Create: `services/core-api/src/DocuMind.Api/Controllers/MlController.cs`
- Create: `services/core-api/src/DocuMind.Api/Hubs/DocumentLockHub.cs`
- Modify: `services/core-api/src/DocuMind.Api/Program.cs`
- Test: `services/core-api/tests/DocuMind.Tests/DocumentsAndLockingTests.cs`

**Interfaces:**
- Consumes: Task 3 Python `/v1/*` JSON schemas (`snake_case`); Task 4 Domain/Auth/Folders
- Produces `.NET 9` endpoints & SignalR Hub (`camelCase` JSON):
  - `GET /api/folders/{folderId:guid}/documents` → `IReadOnlyList<DocumentSummaryDto>`
  - `POST /api/documents` (`multipart/form-data`: `folderId`, `languageHint`, `files`) → `IReadOnlyList<DocumentDetailDto>`
  - `GET /api/documents/{id:guid}` → `DocumentDetailDto` (`id, folderId, folderName, originalFileName, mimeType, fileSizeBytes, pageCount, languageHint, status, hasFace, faceCount, predictedType, confidence, probabilities, explainability, confirmedType, isConfirmed, modelVersion, extractedFields, lockedByUserId, lockedByUsername, lockAcquiredAtUtc, uploadedByUsername, createdAtUtc, updatedAtUtc, pages: [{ pageNumber, width, height, imageUrl, faceBoxes: [{x1,y1,x2,y2}], lines: [{ id, pageNumber, lineIndex, text, confidence, x1, y1, x2, y2 }] }]`)
  - `GET /api/documents/{id:guid}/pages/{pageNumber:int}/image` → image stream (`image/png` or original raster MIME)
  - `DELETE /api/documents/{id:guid}` → `204 No Content` (deletes DB records + physical files)
  - `POST /api/documents/{id:guid}/reanalyze` (`{ languageHint? }`) → `DocumentDetailDto`
  - `PUT /api/documents/{id:guid}/lines` (`{ lines: [{ id, text }] }`) → `DocumentDetailDto` (enforces lock ownership: returns `409 Conflict` if locked by another non-expired user; updates lines, calls Python `/v1/classify` with persisted `doc.HasFace`, refreshes `extractedFields` & unconfirmed `predictedType`)
  - `POST /api/documents/{id:guid}/confirm-type` (`{ confirmedType: "IdCard"|"Document"|"Form" }`) → `{ document: DocumentDetailDto, activeLearning: ActiveLearningResultDto }`
  - `GET /api/documents/{id:guid}/export?format=json|md|txt` → downloadable file attachment
  - `GET /api/ml/metrics` → `ModelMetricsDto`
  - `POST /api/ml/retrain` → `ModelMetricsDto`
  - SignalR Hub `/hubs/documents`:
    - Client-to-server methods: `JoinDocument(Guid documentId)`, `LeaveDocument(Guid documentId)`, `AcquireLock(Guid documentId)`, `ReleaseLock(Guid documentId)`
    - Server-to-client events: `PresenceUpdated`, `LockUpdated`, `DocumentUpdated`

- [ ] **Step 1: Write failing tests in `DocumentsAndLockingTests.cs` (using a deterministic stub/fake `IAiEngineClient` in `WebApplicationFactory`)**

Verify:
1. Uploading a fake `.png` whose bytes start with `MZ` (Windows `.exe` header) returns `400 Bad Request`.
2. Uploading a valid PNG stores it under a `Guid` path, persists `OcrLines`, `HasFace = true`, `FaceBoxes`, `PredictedType = IdCard`, and `ExtractedFields`.
3. Lock enforcement: When User A acquires lock on Document X, User B calling `PUT /api/documents/{id}/lines` gets `409 Conflict`; when User A disconnects/releases lock, User B succeeds (`200 OK`).
4. Editing OCR lines containing `<span style='background:#ff0'>Driver</span>` stores literal string text as submitted (no server HTML corruption) and preserves `doc.HasFace == true` when re-classifying.
5. `POST /api/documents/{id}/confirm-type` marks `IsConfirmed = true`, `ConfirmedType = Form`, and invokes `IAiEngineClient.AddActiveLearningSampleAsync`.
6. `GET /api/documents/{id}/export?format=md` (and `json`, `txt`) returns formatted attachment content.

- [ ] **Step 2: Run `dotnet test` to verify RED state**

Run: `dotnet test services/core-api/DocuMind.sln`
Expected: FAIL.

- [ ] **Step 3: Implement storage validator, `LocalFileStorageService`, `AiEngineHttpClient`, `InMemoryDocumentLockTracker`, `DocumentLockHub`, `DocumentsController`, `MlController`, and `DemoDataSeeder`**

- `FileSignatureValidator` checks exact magic bytes: PNG (`89 50 4E 47`), JPEG (`FF D8 FF`), PDF (`25 50 44 46`), WEBP (`52 49 46 46 ... 57 45 42 50`), TIFF (`49 49 2A 00` or `4D 4D 00 2A`).
- When Python `/v1/analyze` returns `rendered_png_base64` on a page (PDF/TIFF), `LocalFileStorageService` decodes and saves `{docId}_page_{pageNumber}.png` so `GET .../pages/{pageNumber}/image` serves browser-native PNGs for PDFs and TIFFs!
- `DemoDataSeeder` runs on startup when `DemoSeed:Enabled == true` and no users exist: seeds `demo@documind.local` / `Demo1234!` (username `demo`), creates folder `"Sample Documents"`, and if `IAiEngineClient` is reachable, analyzes and seeds the 4 `sample-documents/` files (logging a non-fatal warning if AI engine isn't up yet during isolated startup).

- [ ] **Step 4: Run `dotnet test` to verify GREEN state and commit**

Run: `dotnet test services/core-api/DocuMind.sln`
Expected: All tests PASS.
Commit: `feat(core-api): implement document upload pipeline, AI client, SignalR locking, export, and demo seeder`

---

### Task 6: React 19 + TypeScript Frontend — Workspace, Interactive Document Studio & ML Analytics Dashboard

**Files:**
- Create: `web/package.json`, `web/tsconfig.json`, `web/vite.config.ts`, `web/index.html`
- Create: `web/src/index.css`, `web/src/main.tsx`, `web/src/App.tsx`
- Create: `web/src/types/api.ts`
- Create: `web/src/api/client.ts`
- Create: `web/src/context/AuthContext.tsx`
- Create: `web/src/hooks/useDocumentCollaboration.ts`
- Create: `web/src/components/layout/AppLayout.tsx`
- Create: `web/src/components/folders/UploadModal.tsx`
- Create: `web/src/components/studio/InteractivePageCanvas.tsx`
- Create: `web/src/components/studio/ClassificationCard.tsx`
- Create: `web/src/components/studio/OcrLinesEditor.tsx`
- Create: `web/src/components/studio/ExtractedFieldsPanel.tsx`
- Create: `web/src/pages/AuthPage.tsx`
- Create: `web/src/pages/WorkspacePage.tsx`
- Create: `web/src/pages/DocumentStudioPage.tsx`
- Create: `web/src/pages/AnalyticsPage.tsx`
- Test: `web/src/components/studio/__tests__/DocumentStudio.test.tsx`

**Interfaces:**
- Consumes: Task 4 & Task 5 `.NET 9` REST endpoints (`/api/*`) and SignalR Hub (`/hubs/documents`), configured via `VITE_API_BASE_URL` (defaulting to `""` relative path, with Vite dev proxy `/api` and `/hubs` → `http://localhost:5080`).
- Produces: Production SPA bundle in `web/dist` and Vitest suite verifying studio interactions.

- [ ] **Step 1: Initialize `web/` Vite React-TS project with Tailwind CSS v4, React Router v7, `@microsoft/signalr`, `lucide-react`, and Vitest + Testing Library**

Run `npm install` in `web/` and configure `vite.config.ts` with dev proxy (`/api` and `/hubs` ws:true to `http://localhost:5080`) and `test: { environment: 'jsdom', globals: true }`.

- [ ] **Step 2: Write failing frontend tests in `web/src/components/studio/__tests__/DocumentStudio.test.tsx`**

Verify:
1. Rendering `InteractivePageCanvas` + `OcrLinesEditor` with normalized OCR lines and face boxes draws `<rect>` SVG bounding boxes for lines and faces, and hovering an SVG box highlights the matching line row **without** mutating any `line.text` value with HTML tags (`<span>`), even when `line.text` contains `<script>alert(1)</script>`.
2. When `lockedByOtherUser` is active, line `<input>` fields and *"Save Changes"* button are disabled and display `"Locked by <username>"`.
3. `ClassificationCard` renders probability bars, explainability tokens/face signal, and triggers `onConfirmType("IdCard")` when user confirms/overrides classification.

- [ ] **Step 3: Run `npm test` to verify RED state**

Run: `npm test` (in `web/`)
Expected: FAIL.

- [ ] **Step 4: Implement API client, AuthContext (with 1-click Demo Login `demo@documind.local` / `Demo1234!`), WorkspacePage, DocumentStudioPage (with SignalR hook), and AnalyticsPage**

Ensure image URLs append `?access_token=${token}` so `<img>` loads authenticated page streams directly, and Export buttons download `json | md | txt` via authenticated Blob fetch. Build clean, modern dark/slate UI with high-contrast badges for `IdCard`, `Document`, `Form`, confidence color coding (`>=0.85` emerald, `0.60-0.85` amber, `<0.60` rose), and `3x3` confusion matrix heatmap on `AnalyticsPage`.

- [ ] **Step 5: Run `npm test` and `npm run build` to verify GREEN state and commit**

Run: `npm test` and `npm run build` (in `web/`)
Expected: All Vitest tests PASS and `tsc -b && vite build` succeeds with 0 TypeScript errors.
Commit: `feat(web): build React TypeScript Workspace, interactive SVG Document Studio, and ML Analytics UI`

---

### Task 7: Docker Compose Stack, Nginx Reverse Proxy, GitHub Actions CI, Portfolio `README.md` & End-to-End Smoke Verification

**Files:**
- Create: `services/ai-engine/Dockerfile`
- Create: `services/core-api/Dockerfile`
- Create: `web/Dockerfile`
- Create: `web/nginx.conf`
- Create: `docker-compose.yml`
- Create: `.github/workflows/ci.yml`
- Modify: `README.md`
- Create: `scripts/e2e_smoke_test.py`

**Interfaces:**
- Consumes: `services/ai-engine`, `services/core-api`, `web`, `sample-documents`
- Produces:
  - `docker-compose.yml` exposing full platform at `http://localhost:8080` (`web` Nginx serving SPA + proxying `/api` and `/hubs` to `core-api:8080`, `core-api` connected to `postgres:5432` and `ai-engine:8000`)
  - `.github/workflows/ci.yml` running Python `pytest`, .NET `dotnet test`, and Web `npm test && npm run build`
  - End-to-end verified live stack and portfolio-grade `README.md`

- [ ] **Step 1: Write `Dockerfile`s, `web/nginx.conf`, `docker-compose.yml`, and `.github/workflows/ci.yml`**

- `services/ai-engine/Dockerfile`: `python:3.11-slim`, installs `tesseract-ocr`, `tesseract-ocr-eng`, `tesseract-ocr-srp`, `tesseract-ocr-srp-latn`, `tesseract-ocr-fra`, `libgl1`, `libglib2.0-0`, installs `pyproject.toml` dependencies, copies `app/` and `data/`, exposes `8000` with healthcheck `GET /health`.
- `services/core-api/Dockerfile`: Multi-stage `mcr.microsoft.com/dotnet/sdk:9.0` → `mcr.microsoft.com/dotnet/aspnet:9.0`, copies `sample-documents/` into `/app/sample-documents` for `DemoDataSeeder`, exposes `8080` with healthcheck `GET /health`.
- `web/Dockerfile` & `web/nginx.conf`: Multi-stage `node:24-alpine` → `nginx:1.27-alpine`, `client_max_body_size 25M;`, SPA `try_files $uri /index.html`, `/api/` proxy to `http://core-api:8080/api/`, and `/hubs/` WebSocket upgrade proxy (`Upgrade`, `Connection "upgrade"`) to `http://core-api:8080/hubs/`.
- `docker-compose.yml`: Defines `postgres` (`postgres:16-alpine`), `ai-engine`, `core-api`, and `web` (`8080:80`) with named volumes and service healthcheck dependencies (`condition: service_healthy`).

- [ ] **Step 2: Write `scripts/e2e_smoke_test.py` and run real end-to-end verification across `ai-engine` + `core-api` (+ `docker compose config` / build check)**

`scripts/e2e_smoke_test.py` boots or connects to live `ai-engine` and `core-api`, verifies:
1. Demo user login (`demo@documind.local` / `Demo1234!`) succeeds and seeded `"Sample Documents"` folder contains the 4 analyzed documents (`id-driver-license.png` classified as `IdCard` with `hasFace == True`).
2. Uploading a new sample image creates OCR lines with normalized boxes, face detection, and extracted fields.
3. Updating OCR lines via `PUT /api/documents/{id}/lines` persists edited text and re-runs classification.
4. Confirming document type via `POST /api/documents/{id}/confirm-type` submits an Active Learning sample (and repeating confirmation deduplicates cleanly), `POST /api/ml/retrain` increments model version (`v2`), and `GET /api/ml/metrics` returns valid F1 + `3x3` confusion matrix.

- [ ] **Step 3: Write comprehensive portfolio `README.md`**

Include:
- Project overview & value proposition (*DocuMind Studio — Hybrid .NET 9 + Python Document AI Platform*)
- Mermaid system architecture & Active Learning dataflow diagrams
- **2018 Internship App vs. 2026 Modern Architecture** comparison table (highlighting every engineering upgrade: Forms Auth/plaintext → JWT+Refresh+PBKDF2, 11× Java/IKVM SVM retrain-per-request → cached calibrated Python ML service with SHA-256 deduplicated Active Learning & F1 metrics, transient broken `FaceFlag` → persisted OpenCV face boxes + multimodal fusion, `<map>` `<span>` corruption → normalized SVG Canvas + SignalR real-time locking, ~580 MB tracked DLLs → clean multi-stage Docker Compose + CI; noting `legacy-2018` branch for historical comparison)
- 1-Command Quickstart (`docker compose up --build` → `http://localhost:8080`, Demo login credentials)
- Local Native Development instructions (`.NET 9`, `uv`, `Node 24`) and Hosting deployment guide (Railway / Render / Fly.io / VPS Docker Compose).

- [ ] **Step 4: Run all test suites (`pytest`, `dotnet test`, `vitest`, `e2e_smoke_test.py`, `docker compose config`) and commit**

Expected: 100% of Python, .NET, React, and E2E smoke tests PASS; `docker compose config` validates cleanly.
Commit: `feat: add Docker Compose stack, Nginx proxy, CI workflow, E2E smoke test, and portfolio README`
