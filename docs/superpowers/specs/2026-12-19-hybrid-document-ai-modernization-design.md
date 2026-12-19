# Technical Design Specification: Hybrid Document AI Platform Modernization (2018 → 2026)

- **Date:** 2026-12-19
- **Repository:** `OCR-With-Machine-Learning`
- **Status:** Draft (Pending User Approval)

---

## 1. Intent and the Why

`OCR-With-Machine-Learning` (`OCRInovatec`) began as a 2018 internship project built on ASP.NET MVC 5 (.NET Framework 4.6.1), Entity Framework 6 `.edmx`, offline GNU Octave scripts, `libsvm.net` (running Java LIBSVM via IKVM), and native C++ Tesseract 4.0 / Emgu.CV DLLs manually copied into `IIS Express`, with ~580 MB of compiled binaries and NuGet packages committed directly to Git.

The goal of this modernization is to **transform the repository into a production-grade 2026 portfolio showcase** demonstrating both **modern enterprise .NET 9 engineering** and **authentic Python AI/ML & Document AI engineering**, while preserving and elevating every core idea that made the original project distinctive:
1. Virtual folder document organization and multi-format uploads (images + multi-page PDFs).
2. Interactive split-screen OCR inspection where hovering/clicking bounding boxes on the scanned image highlights and edits the corresponding recognized text lines.
3. Real-time collaborative document edit locking so two users do not overwrite each other's corrections.
4. Multimodal document classification (`ID`, `Document`, `Form`) combining NLP text classification, structural heuristics, and computer-vision face detection.
5. Human-in-the-loop **Active Learning**, where user-verified document labels expand the deduplicated training dataset, trigger background/on-demand model retraining with versioned artifacts, and surface real evaluation metrics (`Macro-F1`, `Accuracy`, `Confusion Matrix`).
6. **Structured Key-Value Field Extraction** tailored to each document class (e.g., extracting names, dates, document numbers, emails, monetary totals).

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
- **Preserve History Cleanly:** Keep the exact existing 2018/2019 commit history untouched on a dedicated `legacy-2018` branch before replacing the active `master` working tree with the modernized monorepo and proper `.gitignore`.
- **One-Command Startup (`docker compose up --build`) + Native Local Dev:** Anyone cloning the repository can boot the entire stack (PostgreSQL, Python AI Service, .NET 9 Web API, React Frontend) with a single `docker compose up --build` command—with **zero paid external API keys required**—and can also run all three services natively on Windows/macOS/Linux (`dotnet run`, `uv run`, `npm run dev`) using SQLite or PostgreSQL.
- **Enterprise .NET 9 Backend:** Clean Architecture (`Domain`, `Application`, `Infrastructure`, `Api`), EF Core Code-First migrations, JWT + Refresh Token authentication with BCrypt/ASP.NET Identity password hashing, strict server-side authorization, SignalR WebSockets for live presence and automatic lock release on disconnect, and resilient typed `HttpClient` integration with the Python AI service.
- **Fast, Stateful Python AI Microservice:** FastAPI service performing OpenCV scan preprocessing & face detection, multilingual OCR (English + Serbian Latin/Cyrillic + PDF rendering), cached in-memory `scikit-learn` classification (`< 10 ms` inference instead of retraining 11 SVMs per request), deduplicated Active Learning model versioning with holdout/stratified CV metrics, and class-aware structured field extraction.
- **Modern Document Studio UI:** React 19 + TypeScript + Vite + Tailwind CSS application featuring virtual folder management, drag-and-drop image/PDF upload, an interactive Zoom/Pan SVG bounding-box Document Studio (color-coded by OCR confidence + face bounding boxes), live SignalR lock presence badges, structured field cards, export (`JSON`, `Markdown`, `TXT`), and an **ML Metrics & Active Learning Dashboard**.
- **Portfolio Polish:** Automated unit & integration tests (`xUnit` for .NET, `pytest` for Python AI, `Vitest` for React), GitHub Actions CI workflow, seeded demo sample documents (reusing the clean test samples from `Data/ImagesForTest`), and a comprehensive `README.md` telling the *2018 → 2026 Architecture Evolution* story with architecture diagrams.

### Non-Goals
- Multi-tenant SaaS billing, OAuth/SSO external providers, or cloud-provider-specific lock-in (AWS Textract / Azure Document Intelligence).
- Training multi-billion-parameter foundation models from scratch inside Docker CPU containers.
- Editing original raster pixels inside the browser (rotation/preprocessing happens non-destructively in the OCR pipeline).

### Anti-Goals (Failure Modes Even If Technically Working)
- **Requiring an OpenAI/Gemini API key just to run OCR or classification:** A recruiter cloning the repo must never hit an API key paywall.
- **Bloating the Git tree or Docker build with multi-gigabyte CUDA/PyTorch images:** CPU-friendly lightweight packages (`onnxruntime`, `scikit-learn`, `opencv-python-headless`, `pymupdf`, `tesseract-ocr` / `rapidocr-onnxruntime`) keep builds fast and reliable on any laptop or CI runner.
- **Keeping any security anti-pattern from 2018:** Plaintext passwords, state-mutating `GET` endpoints, unauthenticated API routes, raw HTML injection of OCR strings, or unbounded uploads are strictly forbidden.

---

## 3. Constraints

1. **Git History Constraint (User Decision):** Existing `master` (`1053b81`) MUST first be branched to `legacy-2018` so the original 2018 internship code remains preserved as historical reference. All tracked legacy binaries and old project files are removed on `master` (or `main` aliased/kept compatible with `origin/master`) in favor of the clean monorepo structure.
2. **Local & Container Toolchain Compatibility:**
   - Host verified toolchains: `.NET SDK 9.0` (and `10.0`), `Python 3.11` with `uv`, `Node.js 24` / `npm 11`, `Docker 28` + `Docker Compose v2.40`.
   - Backend targets **`net9.0`** (LTS-compatible ecosystem support + official `mcr.microsoft.com/dotnet/sdk:9.0` & `aspnet:9.0` container images).
   - Python AI service targets **Python 3.11+** managed via `pyproject.toml` (`uv` compatible) and runs cross-platform without requiring manual Windows Tesseract installation (uses `rapidocr-onnxruntime` as the zero-system-dependency ONNX PaddleOCR engine on all platforms, plus `pytesseract` with `eng+srp+srp_latn` inside Docker or whenever `tesseract` CLI is detected on `PATH`, and `PyMuPDF` (`fitz`) for zero-Poppler PDF page rendering).
3. **Seed Dataset Compatibility:**
   - The 495 rows in legacy `OCRInovatec/Data/data_train.csv` are already token-normalized (`[0-9]+` → `number`, `$` → `dollar`, `€` → `euro`, lowercase, ASCII words).
   - During data migration into `services/ai-engine/data/seed_dataset.csv`, exact duplicate rows (~50 duplicates) are removed and any conflicting labels resolved, yielding ~445 clean seed records (`1 = ID`, `2 = Document`, `3 = Form`).
   - The Python text vectorizer normalizer MUST fix the 2018 regex ordering bugs (matching emails -> `emailaddr`, URLs -> `httpaddr`, `$` -> ` dollar `, `€` -> ` euro `, numbers -> ` number ` *with proper whitespace boundaries* so `$100` becomes `dollar number` rather than `dollarnumber`, while preserving Unicode word characters `\w` for Serbian/multilingual Active Learning additions) so newly OCR'd documents align cleanly with the seed vocabulary.

---

## 4. Approaches Considered

| Approach | Summary | Trade-offs | Verdict |
|---|---|---|---|
| **1. Hybrid Polyglot Microservices (.NET 9 Core API + Python FastAPI AI Engine + React/TS)** | .NET 9 handles Clean Architecture domain, Auth, EF Core, file storage, and SignalR live collaboration; Python FastAPI handles OpenCV preprocessing, face detection, OCR, cached ML classification, Active Learning versioning, and field extraction; React/TS provides the Document Studio UI. Orchestrated via Docker Compose. | Requires maintaining two backend runtimes (.NET + Python) and service-to-service HTTP contracts, but showcases **both** modern enterprise .NET 9 **and** authentic Python AI/ML in a realistic production Document AI topology. | **Selected by User** |
| **2. Pure Modern .NET 9 Full-Stack (.NET 9 + ML.NET / Sdcb.PaddleOCR + React/TS)** | Single ASP.NET Core 9 backend running OCR and ML.NET in-process alongside React frontend. | Simpler single-backend deployment, but weaker showcase of Python ML/NLP tooling. | Rejected |
| **3. Pure Python AI Stack (FastAPI + Python OCR/ML + React/TS)** | Python FastAPI replaces C# entirely for both CRUD/Auth and AI pipelines. | Deep Python focus, but abandons the repository's C#/.NET engineering heritage completely. | Rejected |

---

## 5. Architecture & Component Design

### 5.1 Monorepo Directory Layout

```text
OCR-With-Machine-Learning/
├── .github/workflows/ci.yml              # Build & test (.NET 9, Python pytest, React Vitest/tsc)
├── docs/
│   ├── architecture/                     # Diagrams & 2018-vs-2026 comparison notes
│   └── superpowers/specs/                # Design specifications & implementation plans
├── sample-documents/                     # Curated demo images/PDFs (ID, Form, Document, Serbian sample)
├── services/
│   ├── core-api/                         # .NET 9 Clean Architecture Solution
│   │   ├── src/
│   │   │   ├── DocuMind.Domain/          # Entities, Enums, Value Objects, Domain Interfaces
│   │   │   ├── DocuMind.Application/     # Use-case Services, DTOs, Validators, AI Client Interface
│   │   │   ├── DocuMind.Infrastructure/  # EF Core DbContext, Migrations, LocalFileStorage, AiEngineHttpClient, JWT Auth
│   │   │   └── DocuMind.Api/             # Minimal/Controllers REST API, SignalR DocumentLockHub, OpenAPI/Swagger
│   │   ├── tests/
│   │   │   └── DocuMind.Tests/           # xUnit unit & WebApplicationFactory integration tests
│   │   ├── Dockerfile
│   │   └── DocuMind.sln
│   └── ai-engine/                        # Python 3.11+ FastAPI AI/OCR Microservice
│       ├── app/
│       │   ├── main.py                   # FastAPI entrypoint, lifespan model warm-up, health/metrics
│       │   ├── api/routes.py             # /v1/analyze, /v1/classify, /v1/extract, /v1/train, /v1/metrics
│       │   ├── ocr/                      # PyMuPDF PDF renderer, OpenCV deskew/denoise, RapidOCR + optional Tesseract
│       │   ├── vision/                   # OpenCV face detection (returning face count + normalized bounding boxes)
│       │   ├── ml/                       # Compatible text normalizer, TF-IDF + Calibrated LinearSVC, versioning, CV metrics
│       │   └── extraction/               # Class-specific key-value extractor (ID fields, Form/Invoice fields, Document summary stats)
│       ├── data/
│       │   ├── seed_dataset.csv          # Deduplicated & cleaned 2018 dataset (~445 rows)
│       │   ├── active_learning.jsonl     # Deduplicated user-verified training samples (SHA-256 content hash)
│       │   └── models/                   # Versioned joblib artifacts + metrics_v{N}.json
│       ├── tests/                        # pytest suite for normalizer, OCR, face detector, classifier, active learning
│       ├── Dockerfile
│       └── pyproject.toml
├── web/                                  # React 19 + TypeScript + Vite + Tailwind CSS
│   ├── src/
│   │   ├── api/                          # Typed Axios/Fetch client + SignalR hub hook
│   │   ├── components/
│   │   │   ├── layout/                   # App shell, navigation, user menu
│   │   │   ├── folders/                  # Virtual folder sidebar, upload modal (drag & drop + language picker)
│   │   │   ├── studio/                   # Split-screen Document Studio (SVG bounding box viewer + line editor + field cards)
│   │   │   └── analytics/                # ML Metrics & Active Learning dashboard (Confusion Matrix, F1, Retrain trigger)
│   │   ├── pages/                        # Login/Register, Workspace, DocumentStudio, MlAnalytics
│   │   └── types/
│   ├── Dockerfile                        # Multi-stage build -> Nginx (with /api and /hubs reverse proxy in Docker)
│   └── package.json
├── .gitignore
├── docker-compose.yml
└── README.md
```

---

### 5.2 System Data Flow

```mermaid
sequenceDiagram
    participant U as React UI (Document Studio)
    participant API as .NET 9 Core API + SignalR
    participant DB as PostgreSQL / SQLite
    participant AI as Python FastAPI AI Engine

    U->>API: POST /api/documents (Multipart Image/PDF + VirtualFolder + LanguageHint)
    API->>API: Validate MIME/magic bytes, size (<= 20 MB), sanitize filename, store UUID file
    API->>DB: Insert Document (Status = Processing)
    API->>AI: POST /v1/analyze (file stream + language_hint)
    AI->>AI: Render PDF/Image -> OpenCV preprocess -> Face Detection -> OCR Lines + Boxes
    AI->>AI: Cached Classifier (Probabilities + Face/Length Fusion) + Key-Value Extraction
    AI-->>API: AnalyzeResponse (pages, lines[bbox, text, confidence], faces[bbox], prediction, probabilities, extracted_fields, model_version)
    API->>DB: Persist OCR lines, FaceCount, FaceBoxes, PredictedClass, Confidence, ExtractedFieldsJson (Status = Ready)
    API-->>U: 201 Created (Full Document Detail DTO)

    U->>API: SignalR JoinDocument(docId) & AcquireLock(docId)
    API-->>U: Broadcast LockStateChanged(docId, lockedByUser)
    U->>API: PUT /api/documents/{id}/content (Edited OCR lines / Extracted fields)
    U->>API: POST /api/documents/{id}/confirm-classification (ConfirmedClass: ID | Document | Form)
    API->>DB: Mark IsClassificationConfirmed = true, ConfirmedClass
    API->>AI: POST /v1/active-learning/samples (text, has_face, word_count, confirmed_class, doc_hash)
    AI->>AI: Deduplicate by SHA-256 hash, append to active_learning.jsonl, optional/auto retrain v{N+1}
    AI-->>API: Updated DatasetStats & ModelVersion
```

---

### 5.3 Component 1: Python FastAPI AI Microservice (`services/ai-engine`)

1. **Image Preprocessing & Multi-page PDF Support (`app/ocr/`):**
   - Accepts `.png`, `.jpg`, `.jpeg`, `.webp`, `.tiff`, and `.pdf` (up to 10 pages per PDF; configurable).
   - If PDF: `PyMuPDF` (`fitz`) renders pages at `200 DPI` to PNG/NumPy RGB arrays (saved/indexed per page so multi-page PDFs work cleanly; Page 1 is primary preview with page switcher in UI).
   - OpenCV preprocessing: EXIF auto-orientation, grayscale + CLAHE contrast normalization for OCR copy, mild deskew angle estimation when skew `> 1.5°`.
   - **OCR Engine Strategy (Builder Call):**
     - Supports two pluggable engines behind `OcrBackend`:
       1. `RapidOcrBackend` (`rapidocr-onnxruntime` — ONNX PaddleOCR DBNet + SVTR): Default cross-platform engine requiring zero OS binaries; returns accurate rotated/axis-aligned bounding boxes `[x1, y1, x2, y2]` normalized to `[0..1]` image coordinates plus per-line confidence `[0..1]`.
       2. `TesseractBackend` (`pytesseract` when `tesseract` binary is available, pre-installed inside `ai-engine/Dockerfile` with `eng`, `srp`, `srp_latn`, `fra`): Used automatically when `language_hint` specifies Serbian Cyrillic (`srp`) or `srp+srp_latn`, falling back gracefully to `RapidOcrBackend` if `tesseract` is absent in bare Windows host runs.
2. **Computer Vision Face Detection (`app/vision/`):**
   - Runs OpenCV frontal face detection (OpenCV DNN YuNet ONNX if bundled `< 350 KB` model file present, with built-in OpenCV Haar/LBP cascade fallback) returning `has_face: bool`, `face_count: int`, and normalized `face_boxes: list[BoundingBox]` so the UI actually draws `[Face Detected]` overlay boxes on ID cards!
   - Crucially, `has_face` and `face_boxes` are **persisted in the `.NET` database** so face evidence is never lost across HTTP requests (fixing the 2018 transient `FaceFlag` bug).
3. **Machine Learning Classifier & Active Learning (`app/ml/`):**
   - **Classes:** `1 = ID`, `2 = Document`, `3 = Form` (plus `"Unknown"` threshold when max calibrated probability `< 0.40`).
   - **Text Normalizer:** Bug-fixed version of the 2018 normalizer:
     1. Unicode NFKC + lowercase
     2. URLs → ` httpaddr `
     3. Emails → ` emailaddr `
     4. `$` → ` dollar `, `€` → ` euro `
     5. Number sequences `\d+` → ` number ` (always space-padded so tokens never fuse into `dollarnumber`)
     6. Keep Unicode letters/digits (`[^\w\s]` → space), collapse whitespace, drop 1–2 char noise tokens except meaningful abbreviations (`id`, `no`, `cv`), filter clean UTF-8 English/French/Serbian stopwords.
   - **Model Pipeline:** `TfidfVectorizer(ngram_range=(1, 2), sublinear_tf=True, max_features=12000)` + `CalibratedClassifierCV(LinearSVC(class_weight="balanced", C=1.0), cv=5)` trained once at startup (if no cached `.joblib` exists) and loaded into memory (`app.state.classifier`).
   - **Multimodal Decision Fusion:** Combines Platt-calibrated text probabilities with bounded, re-normalized structural priors (when `has_face == True` and word count `< 180`, boosts `ID` log-odds; when word count `> 250` and prose sentence density is high, boosts `Document`; when colon/blank-line/field-label density is high, boosts `Form`), always returning valid probabilities summing to `1.0` alongside an **explainability summary** (`top_contributing_tokens` from linear SVM weights + active visual/structural signals!).
   - **Active Learning & Versioning:**
     - `POST /v1/active-learning/samples` computes `sha256(normalized_text)` and checks against `seed_dataset.csv` + `active_learning.jsonl` so duplicate submissions never leak or poison cross-validation.
     - `POST /v1/train` (also triggered automatically every `N = 5` new verified samples or manually from the UI *"Retrain Model"* button) runs stratified 5-fold cross-validation on the combined deduplicated dataset, computes `accuracy`, `macro_f1`, per-class `precision/recall/f1`, and the `3x3 confusion_matrix`, writes `model_v{N}.joblib` + `metrics_v{N}.json`, and atomically hot-swaps the in-memory model under an `asyncio.Lock`.
4. **Structured Key-Value Field Extraction (`app/extraction/`):**
   - Deterministic + heuristic NLP pattern extractor tailored by predicted/confirmed class:
     - **`ID`:** `full_name`, `document_number`, `date_of_birth`, `expiry_date`, `nationality_or_issuer`.
     - **`Form`:** `form_title`, `dates`, `emails`, `phone_numbers`, `monetary_amounts`, `key_value_pairs` (lines matching `Label: Value`).
     - **`Document`:** `title_guess`, `word_count`, `estimated_reading_time_sec`, `dates`, `emails`, `urls`, `top_keywords`.
5. **Internal Python Endpoints:**
   - `GET /health`
   - `POST /v1/analyze` (multipart file + `language_hint`)
   - `POST /v1/classify` (re-classify edited text + persisted `has_face`)
   - `POST /v1/active-learning/samples`
   - `POST /v1/train`
   - `GET /v1/metrics` (returns active model version, version history, class distribution, confusion matrix, F1 scores)

---

### 5.4 Component 2: .NET 9 Core Backend (`services/core-api`)

1. **Database Schema (EF Core — PostgreSQL in Docker, SQLite fallback for zero-Docker local dev):**
   - **`Users`**: `Id (Guid)`, `Username (unique)`, `Email (unique)`, `FirstName`, `LastName`, `PasswordHash`, `CreatedAtUtc`.
   - **`VirtualFolders`**: `Id (Guid)`, `Name`, `Slug`, `CreatedByUserId`, `CreatedAtUtc` *(explicit first-class entity so empty folders can exist and folder metadata doesn't depend on fixed-length `nchar(255)` string hacks!)*.
   - **`Documents`**: `Id (Guid)`, `FolderId (Guid FK)`, `OriginalFileName`, `StoredFilePath`, `MimeType`, `FileSizeBytes`, `PageCount`, `LanguageHint`, `Status (Pending | Processing | Ready | Failed)`, `ErrorMessage`, `HasFace (bool)`, `FaceCount (int)`, `FaceBoxesJson`, `PredictedType (Unknown | IdCard | Document | Form)`, `Confidence (double)`, `ProbabilitiesJson`, `ExplainabilityJson`, `ConfirmedType (nullable)`, `IsConfirmed (bool)`, `ModelVersion (string)`, `ExtractedFieldsJson`, `UploadedByUserId`, `LockedByUserId (nullable)`, `LockAcquiredAtUtc (nullable)`, `CreatedAtUtc`, `UpdatedAtUtc`.
   - **`DocumentPages`**: `Id (Guid)`, `DocumentId (Guid FK)`, `PageNumber (int)`, `ImagePath`, `Width`, `Height`.
   - **`OcrLines`**: `Id (Guid)`, `DocumentId (Guid FK)`, `PageNumber (int)`, `LineIndex (int)`, `Text`, `Confidence (double)`, `X1`, `Y1`, `X2`, `Y2` *(normalized `[0..1]` floats so responsive resizing needs zero `<map>` DOM hacks and never corrupts text with `<span>` tags!)*.
   - **`RefreshTokens`**: `Id (Guid)`, `UserId`, `TokenHash`, `ExpiresAtUtc`, `RevokedAtUtc`.
2. **REST API Endpoints (All protected by `[Authorize]` except `/api/auth/*` and `/health`):**
   - `POST /api/auth/register`, `POST /api/auth/login`, `POST /api/auth/refresh`, `POST /api/auth/logout`, `GET /api/auth/me`
   - `GET /api/folders`, `POST /api/folders`, `DELETE /api/folders/{id}`
   - `GET /api/folders/{id}/documents`, `POST /api/documents` (multipart upload into folder), `GET /api/documents/{id}`, `GET /api/documents/{id}/pages/{pageNumber}/image`, `DELETE /api/documents/{id}`
   - `POST /api/documents/{id}/reanalyze` (re-runs OCR + Vision + Classification)
   - `PUT /api/documents/{id}/lines` (saves edited OCR lines — requires caller to hold active lock or document unlocked, re-runs text classification & field extraction)
   - `POST /api/documents/{id}/confirm-type` (confirms/overrides `IdCard | Document | Form` and submits deduplicated sample to Python Active Learning)
   - `GET /api/documents/{id}/export?format=json|md|txt`
   - `GET /api/ml/metrics`, `POST /api/ml/retrain` (proxies Python AI metrics & retraining)
3. **Real-Time Collaborative Locking (`SignalR` — `/hubs/documents`):**
   - Events: `JoinDocument(documentId)`, `LeaveDocument(documentId)`, `AcquireLock(documentId)`, `ReleaseLock(documentId)`.
   - Broadcasts: `PresenceUpdated(documentId, activeViewers[])`, `LockUpdated(documentId, lockedByUser?, lockedAtUtc?)`, `DocumentUpdated(documentId)`.
   - Server tracks `ConnectionId -> (UserId, DocumentId)` in a thread-safe `ConcurrentDictionary` + stale lock TTL (15 min) so closing a browser tab immediately releases the edit lock and notifies other open tabs in real time!
4. **Demo Data Seeder:**
   - On first startup in Development/Demo mode, optionally seeds a demo user (`demo@documind.local` / `Demo1234!`) and a *"Sample Documents"* folder pre-populated with the 4 curated test documents (`Driver Licence 1.png`, `Form 1.jpg`, `Doc 1.jpg`, `default_enzynorm.png`) so a portfolio reviewer logging in immediately sees populated folders, bounding boxes, face detection, and ML metrics without even having to find test images first.

---

### 5.5 Component 3: React + TypeScript Frontend (`web/`)

1. **Auth & Onboarding:** Clean login/register screen with a one-click *"Sign in with Demo Account"* button for portfolio reviewers.
2. **Workspace (Virtual Folders & Upload):**
   - Left sidebar for creating/selecting/deleting Virtual Folders with document counts; main grid/table showing document thumbnails, detected type badge (`ID Card`, `Document`, `Form`), confidence pill, face-detected icon, lock status badge, and search/filter.
   - Drag-and-drop upload modal supporting multiple images & PDFs plus language selector (`Auto / English`, `Serbian (Latin + Cyrillic)`, `Multilingual`).
3. **Document Studio (`/documents/:id`):**
   - **Left Pane (Interactive Canvas/SVG Viewer):** Zoom (`+ / - / Fit`), Rotate view, Page selector (for PDFs), toggleable SVG overlay rendering OCR line boxes (green `>= 85%`, amber `60–85%`, red `< 60%` confidence) and blue `[Face]` detection boxes. Hovering or clicking a box smoothly scrolls to and highlights the line on the right; hovering/focusing a line on the right highlights the box on the image.
   - **Right Pane (Inspector & Editor):**
     - **Live Collaboration Bar:** Shows active viewers via SignalR, *"Acquire Edit Lock"* / *"Locked by X"* toggle, *"Re-run OCR"*, and *"Export (JSON / Markdown / TXT)"*.
     - **Classification & Explainability Card:** Probability bars for `ID Card`, `Document`, `Form`; explainability chips (*"Face detected (+ID)"*, *"Top tokens: license, driver, dob"*); and Active Learning confirmation bar (*"Confirm / Correct Type"* → feeds Active Learning).
     - **Tabs:** `OCR Lines` (clean per-line inputs when locked — zero `innerHTML` or `<span>` corruption!) and `Extracted Fields` (structured key-value cards).
4. **ML Metrics & Active Learning Page (`/analytics`):**
   - Displays current model version (`v1`, `v2`, ...), dataset breakdown (Seed vs. Active Learning verified samples per class), `Macro-F1` and `5-Fold CV Accuracy`, visual `3x3 Confusion Matrix` heatmap, version history table, and a *"Trigger Model Retrain"* action.

---

### 5.6 Security Hardening Summary
- Passwords hashed with ASP.NET Core `PasswordHasher<User>` (PBKDF2-HMAC-SHA512) / BCrypt.
- All document/folder/ML endpoints require valid JWT Bearer token; state mutations strictly use `POST` / `PUT` / `DELETE` (never `GET`).
- Uploads validated by file size (`<= 20 MB`), extension whitelist, **and** magic-byte header signature (`PNG`, `JPEG`, `WEBP`, `TIFF`, `PDF`); stored outside webroot using random `Guid` filenames (zero path traversal risk).
- React JSX auto-escaping everywhere (zero `dangerouslySetInnerHTML` on filenames or OCR text).
- Active Learning appends serialized as strict JSON Lines (`.jsonl`) with SHA-256 content deduplication and `asyncio.Lock` concurrency protection (zero CSV injection).

---

## 6. User Decisions vs. Builder Calls

### Decided by User
1. **Project Purpose:** Modern .NET + AI/ML portfolio project to showcase engineering skills.
2. **Architecture Choice:** Option #1 — Hybrid `.NET 9 Core Backend + Python FastAPI AI Microservice + React/TypeScript Frontend` orchestrated via Docker Compose.
3. **Legacy Code & Git History:** Preserve the existing 2018/2019 commits intact on a `legacy-2018` branch before modernizing the active branch.
4. **Core Feature Set:** Approved 100% local open-source AI pipeline (zero required paid API keys), SignalR real-time document locking, interactive Document Studio UI with face & text bounding boxes, structured field extraction, and ML Metrics / Active Learning dashboard.

### Our Technical Proposals / Builder Calls
1. **Database Dual-Mode:** PostgreSQL 16 in `docker-compose.yml` + automatic SQLite provider option (`DatabaseProvider=Sqlite` in `appsettings.Development.json`) so running `dotnet run` locally works even when Docker Desktop is stopped.
2. **Cross-Platform OCR & PDF Libraries:** `PyMuPDF` for zero-Poppler PDF rendering and `rapidocr-onnxruntime` (ONNX PaddleOCR) + automatic `pytesseract` (`eng+srp+srp_latn+fra`) support inside Docker so both Windows `uv run` and Linux Docker containers work with zero manual binary installs.
3. **Seeded Demo Mode:** Automatic seeding of a demo account and 4 real sample documents from the legacy test folder so reviewers can test every screen immediately after `docker compose up`.

### Left to the Builder During Implementation
- Exact Tailwind color palette / component primitives (clean modern slate/indigo aesthetic with dark/light contrast).
- Exact REST DTO field casing conventions (`camelCase` JSON across all external HTTP & SignalR payloads).
- Exact hyperparameters of the `CalibratedClassifierCV(LinearSVC)` and heuristic prior weights (to be validated via `pytest` against the cleaned 445-row seed dataset achieving `>= 90%` stratified 5-fold CV F1).
