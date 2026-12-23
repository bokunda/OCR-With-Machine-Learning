# GlyphLedger — Hybrid .NET 10 & Python Document AI Platform

[![CI](https://github.com/bokunda/glyphledger/actions/workflows/ci.yml/badge.svg)](.github/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![Python 3.14](https://img.shields.io/badge/Python-3.14-3776AB?logo=python&logoColor=white)
![FastAPI](https://img.shields.io/badge/FastAPI-0.115%2B-009688?logo=fastapi&logoColor=white)
![React 19](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=0B1120)
![TypeScript](https://img.shields.io/badge/TypeScript-7-3178C6?logo=typescript&logoColor=white)
![Docker Compose](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-emerald.svg)](LICENSE)

**GlyphLedger** is a full-stack, local-CPU **Document AI, Interactive OCR, Collaborative Editing & Human-in-the-Loop Active Learning platform**.

Users organize scanned images and multi-page PDFs into private or shared folders, work through a **review queue of the lines the OCR was least sure about**, inspect confidence-colored OCR and face-detection bounding boxes side-by-side with recognized lines, acquire real-time WebSocket edit locks via **ASP.NET Core SignalR**, extract structured key-value fields (`ID Card`, `Form`, `Document`, `Invoice`), and feed human-verified classifications back into a **SHA-256 deduplicated, versioned scikit-learn Active Learning pipeline** — with **zero paid external API keys required**.

**Live demo:** [glyphledger.bitcrafta.com](https://glyphledger.bitcrafta.com). The demo account is shared by all visitors, so do not upload real documents to it.

> **Historical Context:** Originally created as a 2018 software engineering internship project (preserved intact on branch `legacy-2018` at commit `1053b81`), this repository has been completely re-architected from the ground up into a polyglot `.NET 10 + Python FastAPI + React 19` production reference architecture.

---

## Screenshots

**Review** — every line the OCR was unsure about, from all documents, least certain first. Compare it with the scan, press Enter, and the next one is there:

![Review queue showing a misread signature next to its place on the scan](docs/screenshots/review.png)

**Document Studio** — OCR boxes colored by confidence, detected faces, and an editable line list kept in sync. The yellow marker shows the same line on both sides:

![Document Studio showing a sample driver license with OCR and face boxes next to the recognized lines](docs/screenshots/document-studio.png)

**Invoices** — fields read from a Serbian invoice, next to its table and payment code. "Ugovor" is a field the folder's owner added:

![Fields read from a made-up Serbian invoice with a table and a payment QR code](docs/screenshots/invoice.png)

**Documents** — folders with the predicted type, confidence and lines still to check in every document:

![Workspace with four analyzed sample documents](docs/screenshots/workspace.png)

**Model** — cross-validated classification accuracy, where the classifier goes wrong, and the reading accuracy measured from people's corrections:

![Model page with the accuracy, a confusion matrix and per-class metrics](docs/screenshots/ml-analytics.png)

<details>
<summary><strong>Search, extracted fields and phone capture</strong></summary>

![Search for a word typed in Cyrillic finding a line printed in Latin script](docs/screenshots/search.png)

![Document number and dates extracted from the sample driver license](docs/screenshots/extracted-fields.png)

<img src="docs/screenshots/phone-capture.png" width="320" alt="A photographed invoice on a phone with the corners of the page marked, in Serbian">

</details>

---

## 1-Command Quickstart (Docker Compose)

Boot **PostgreSQL 16**, the **Python FastAPI AI Engine** (pre-installed with ONNX RapidOCR + multilingual Tesseract `eng`/`srp`/`srp_latn`/`fra`), the **.NET 10 Core API + SignalR Hub**, and the **React 19 + Nginx Reverse Proxy** with a single command:

```bash
docker compose up --build
```

Once healthy, open **[http://localhost:8080](http://localhost:8080)** and click **"Open the demo account"** (or use the seeded reviewer credentials below):

| Field | Value |
| --- | --- |
| **Web Studio URL** | `http://localhost:8080` |
| **Demo Email / Username** | `demo@glyphledger.local` (or `demo`) |
| **Demo Password** | `Demo1234!` |
| **Pre-Seeded Workspace** | `"Sample Documents"` folder with 4 live-analyzed samples (Driver License with Face Detection, Blank Rental Invoice, Multi-column Article, and Serbian Latin Product Leaflet) |

---

## Architecture Evolution: 2018 Internship Project vs. 2026 Production Re-Architecture

The original 2018 codebase (`legacy-2018`) established the core product vision — virtual folders, bounding-box OCR highlighting, collaborative document locking, face-assisted document classification, and user-driven retraining — but suffered from severe framework coupling, performance bottlenecks, and security vulnerabilities typical of early student prototypes.

| Dimension | `legacy-2018` (2018 Internship Monolith) | `2026` Hybrid Polyglot Architecture |
| --- | --- | --- |
| **Backend & Persistence** | ASP.NET MVC 5 (`.NET Framework 4.6.1`, Windows/IIS-only), EF6 Database-First `.edmx`, manual SQL script setup, fixed-width `nchar(255)` columns requiring `.Trim()` everywhere. | **.NET 10 Clean Architecture** (`Domain`, `Application`, `Infrastructure`, `Api`), cross-platform Kestrel, EF Core 10 Code-First supporting **PostgreSQL 16** (Docker) and **SQLite** (zero-Docker local dev). |
| **ML Inference Latency** | **Retrained 11 SVMs from CSV on every single classification request** via `libsvm.net` (Java LIBSVM transpiled through IKVM bytecode) + offline GNU Octave scripts. | **Stateful Python FastAPI AI Microservice**: `TfidfVectorizer(1..2)` + Platt-calibrated `CalibratedClassifierCV(LinearSVC)` warmed at startup (`< 10 ms` in-memory inference) with versioned `.joblib` artifacts (`v1`, `v2`, ...). |
| **Multimodal Vision & Face Evidence** | Emgu.CV Haar cascade stored face hits in a transient per-request field (`FaceFlag`) that was **lost across HTTP requests** when users later clicked *Classify*. | OpenCV frontal face detection returns normalized `[0..1]` face bounding boxes persisted in `.NET` (`HasFace`, `FaceCount`, `FaceBoxesJson`), rendered live on the canvas, and fused into calibrated log-odds priors during re-classification. |
| **OCR & Multilingual PDF Pipeline** | Manual C++ `tesseract`/`leptonica` DLLs copied into `C:\Program Files\IIS Express`; single-image uploads only; raw `<span>` HTML injected directly into saved OCR text. | Dual OCR backend: zero-dependency **ONNX PaddleOCR (`rapidocr`, PP-OCRv6)** + **Tesseract (`eng`, `srp`, `srp_latn`, `fra`)** auto-routing for Serbian Cyrillic, OpenCV CLAHE contrast + deskew preprocessing, and **PyMuPDF (`fitz`)** 200-DPI multi-page PDF rendering. |
| **Active Learning Integrity** | Appended raw unescaped OCR text directly to `data_train.csv` with no deduplication or evaluation metrics (vulnerable to CSV injection & train/test leakage). | **SHA-256 normalized-content deduplication** against both seed (`511` rows) and `active_learning.jsonl`, thread-safe hot-swapping, and **5-Fold Stratified Cross-Validation** reporting `Macro-F1`, `Accuracy`, per-class `Precision/Recall/F1`, and a `4x4 Confusion Matrix`. |
| **Text Normalizer Correctness** | Regex ordering fused `$100` into `dollarnumber` (missing token boundary) and stripped non-ASCII characters. | Boundary-safe Unicode NFKC normalizer (`httpaddr`, `emailaddr`, `dollar`, `euro`, `number` always space-padded) preserving Cyrillic/Latin Unicode word tokens while remaining 100% compatible with the 2018 seed vocabulary. |
| **Collaborative Edit Locking** | `LockUnlock` DB bit flag toggled via `beforeunload` AJAX — crashed tabs left documents **permanently deadlocked**. | **ASP.NET Core SignalR WebSockets (`/hubs/documents`)** tracking live viewer presence and connection ownership in-memory with 15-minute TTL fallback; closing a browser tab releases locks and broadcasts `LockUpdated` immediately. |
| **Security Posture** | Plaintext SQL passwords, unauthenticated endpoints, state-mutating `GET` routes, raw filename/HTML DOM injection (XSS), arbitrary file uploads into `~/UsersData/`, ~580 MB of binaries committed to Git. | **PBKDF2-HMAC-SHA512** password hashing, **JWT Access + Rotated SHA-256 Refresh Tokens**, `[Authorize]` on all domain/ML routes, **magic-byte file signature validation** (`PNG/JPEG/WEBP/TIFF/PDF <= 20 MB`), UUID storage outside webroot, and strict React JSX escaping. |
| **Frontend UX** | jQuery + Bootstrap 3 + static HTML `<map><area>` pixel coordinates that broke whenever the viewport resized. | **React 19 + TypeScript 7 + Vite 8 + Tailwind CSS 4**: responsive SVG overlay Document Studio (zoom, pan, confidence color coding, bidirectional hover/click line sync), structured field extraction cards, and an **model quality page**. |

---

## System Architecture

```mermaid
flowchart LR
    Browser["React 19 Document Studio (SVG Canvas + SignalR Client)"]
    Nginx["Nginx 1.27 Reverse Proxy (:8080)"]
    CoreApi[".NET 10 Core API + SignalR Hub (:8080)"]
    Postgres[("PostgreSQL 16 / SQLite")]
    Storage[("UUID File Storage<br/>(Volume or S3 Bucket)")]
    AiEngine["Python 3.14 FastAPI AI Engine (:8000)"]
    Models[("Versioned Joblib Models + Active Learning JSONL")]

    Browser -->|"HTTP /api/* & WS /hubs/documents"| Nginx
    Nginx -->|"Proxy /api/* & WebSocket Upgrade /hubs/*"| CoreApi
    CoreApi -->|"EF Core 10"| Postgres
    CoreApi -->|"Magic-Byte Validated Streams"| Storage
    CoreApi -->|"Typed HttpClient (/v1/analyze, /v1/classify, /v1/train)"| AiEngine
    AiEngine -->|"Hot-Swap Model Artifacts (v1..vN)"| Models
```

### Multimodal Document Analysis & Active Learning Pipeline

```mermaid
sequenceDiagram
    participant UI as React 19 Studio
    participant API as .NET 10 Core API + SignalR
    participant AI as Python FastAPI AI Engine
    participant DB as PostgreSQL / SQLite

    UI->>API: POST /api/documents (Image/PDF + FolderId + LanguageHint)
    API->>API: Validate Magic Bytes & Size (<= 20 MB), Store UUID Original
    API-->>UI: 201 Created (Status Pending)
    Note over API: Background worker takes the next document
    API->>AI: POST /v1/analyze (Multipart Stream + language_hint)
    AI->>AI: PyMuPDF PDF Render -> OpenCV Deskew/CLAHE -> Frontal Face Detection
    AI->>AI: RapidOCR / Tesseract Lines + Normalized [0..1] Bounding Boxes
    AI->>AI: Multimodal Fusion (Calibrated LinearSVC + Face/Layout Priors) + Field Extraction
    AI-->>API: Pages, Lines, FaceBoxes, Probabilities, Explainability, ExtractedFields
    API->>DB: Persist Pages, OcrLines (Original Text Kept) & Metadata
    API-->>UI: SignalR DocumentUpdated (Status Ready or Failed)

    UI->>API: SignalR JoinDocument & POST /api/documents/{id}/lock
    API-->>UI: Broadcast LockUpdated & PresenceUpdated
    UI->>API: GET /api/review, then POST /api/review/{lineId} (Confirm or Correct Unsure Lines)
    UI->>API: PUT /api/documents/{id}/lines (Human OCR Line Corrections)
    API->>AI: POST /v1/classify (Re-score Edited Text + Persisted HasFace)
    UI->>API: POST /api/documents/{id}/confirm-type (IdCard | Document | Form | Invoice)
    API->>AI: POST /v1/active-learning/samples (SHA-256 Deduplication + Auto-Retrain Every 5 Samples)
    AI-->>API: ActiveLearningResult (Accepted / Deduplicated / ModelVersion)
```

---

## Key Engineering Highlights

### 1. Enterprise .NET 10 Clean Architecture & Real-Time Collaboration (`services/core-api`)
- **Strict Layer Separation:** `GlyphLedger.Domain` (entities & enums with zero framework dependencies) → `GlyphLedger.Application` (DTO contracts & service interfaces) → `GlyphLedger.Infrastructure` (EF Core persistence, magic-byte `FileSignatureValidator`, PBKDF2/JWT auth, thread-safe `InMemoryDocumentLockTracker`, `AiEngineHttpClient`, `DemoDataSeeder`) → `GlyphLedger.Api` (REST controllers & SignalR `DocumentLockHub`).
- **Background Reading:** An upload is stored and answered at once; a worker reads the documents one by one, retries when the AI engine is away, and resumes unfinished documents after a restart because the queue is rebuilt from the database.
- **Private Folders & Sharing:** Folders are visible to their owner and the people the owner adds. Every document, image, search, export and SignalR call goes through the same `AccessibleTo` filter, and anything else answers `404`.
- **Review Queue & Honest Accuracy (`/api/review`):** Lines read with less than 95% confidence wait for a person. A line counts as only as sure as its weakest spot, so one badly read character or a dropped space is not hidden by the average. The original OCR text is kept beside each correction, so the reading accuracy is measured (edit distance) rather than assumed.
- **Search in Any Script (`/api/search`):** Case, accents and Serbian Cyrillic/Latin are folded into one form, so `уживајте` finds `Uživajte` and opens it marked on the scan.
- **Searchable PDF Export:** Any document downloads as a PDF that looks like the original, with the corrected text (Latin and Cyrillic) invisibly in place, so it can be searched and copied.
- **Duplicate Warning:** A file you already have, under any name, is recognized by its SHA-256 hash and shown with its folder before it is stored twice.
- **Your Account, Your Data:** Changing the password signs out other devices; deleting the account removes its folders, files and training samples.
- **Folder Export:** One row per document with every extracted (and hand-corrected) field, as CSV or Excel, with spreadsheet formulas neutralized.
- **Safe to Host Publicly:** Rate limits on sign-in, registration, uploads and retraining, a demo account that resets itself, and EF Core migrations for both database providers.
- **Real-Time Presence & Resilient Locking:** Supports both SignalR WebSocket presence/locking (`/hubs/documents`) and REST locking (`/api/documents/{id}/lock`) enforced uniformly on `PUT /lines`, `PUT /fields`, `POST /review/{lineId}`, `POST /reanalyze`, and `POST /confirm-type` (`409 Conflict` when locked by another user, automatic release on socket disconnect or 15-minute TTL expiry).
- **Protected Media Streaming:** Page raster images (`/api/documents/{id}/pages/{pageNumber}/image`) remain protected behind JWT authentication while supporting controlled `?access_token=` bearer extraction scoped exclusively to `/api/documents` and `/hubs/documents`.

### 2. Local-CPU Python Document AI & Active Learning Engine (`services/ai-engine`)
- **Zero-API-Key Multimodal Pipeline:** Combines `PyMuPDF` multi-page PDF rasterization, OpenCV CLAHE contrast enhancement, mild skew correction, frontal face detection, and dual-engine OCR (`RapidOCR` ONNX PaddleOCR + `Tesseract` Cyrillic/Latin support).
- **Explainable Multimodal Classification:** Fuses calibrated TF-IDF + `LinearSVC` probabilities (`Macro-F1 ~ 0.96` on 5-fold stratified CV) with visual face priors and key-value layout density, returning both calibrated class probabilities and top linear SVM feature weights + structural signal chips (`ExplainabilityInfo`).
- **Invoices, Bills and Receipts:** A type of their own, in Serbian (both scripts) and English. Issuer and buyer with tax IDs, number, dates, net, VAT, total, currency and account are read from where they stand on the page; check digits and sums are verified, a QR code beats recognized text, and a doubtful value stays empty. A folder's Excel file gets an "Invoices" sheet with real dates and numbers.
- **Tables to Excel:** Tables are found by their ruled lines or by text that lines up in columns, also on slanted scans. Cells refer to the recognized lines, so a correction shows up in the table; each table becomes a sheet with real numbers. Merged cells and tables that continue on the next page are not handled.
- **Your Own Fields:** A folder's owner can name a value once, such as "Contract number", and what it is called on paper. It is looked for next to those labels in every document of the folder, also in those already read, can be corrected by hand, and gets its own column in the folder export.
- **Phone Capture:** On a phone or tablet, "Take a photo" opens the camera. The corners of the page are suggested by the server from a small copy that is not stored, can be moved by finger or keyboard, and the page is cut out and straightened in the browser. Only the finished picture is uploaded, without the location the phone wrote into the photo.
- **API Keys and Webhooks:** Your own program can upload, read, search and export with a key that is shown once and stored only as a hash. A webhook tells your server when a document was read, signed with HMAC-SHA256 and without anything from the document. Webhooks only go to public https addresses, checked at the moment of connecting. See [docs/API.md](docs/API.md).
- **QR Codes and Barcodes:** Codes are read and marked on the page (`zxing-cpp`). NBS IPS payment codes show the account, payee, amount and reference with their check digits verified; Serbian fiscal receipts show the amount, time and number held in the code itself. The server never opens an address from a code.
- **Class-Aware Key-Value Extraction:** Automatically extracts structured fields tailored to the predicted class (`IdCard`: full name, document number, DOB, expiry date; `Form`: form title, `Label: Value` pairs, dates, emails, phone numbers, monetary amounts; `Document`: title, word count, reading time, top keywords, entities).
- **Leak-Free Active Learning:** Normalizes submitted text and computes `SHA-256` content digests against all seed and active-learning samples so repeated confirmations never inflate cross-validation metrics.

### 3. Interactive React 19 SVG Document Studio & ML Analytics (`web`)
- **English and Serbian Interface:** The language follows the browser until you pick one. Every text is typed, so a missing translation fails the build, and API errors carry a `code` that the app explains in either language. `/sr/` is a landing page of its own for search engines.
- **Split-Screen SVG Bounding-Box Studio:** Renders normalized `[0..1]` OCR line overlays color-coded by recognition confidence (green `>= 95%` or checked by a person, amber `60–94%`, red `< 60%`) alongside dashed `Face` detection boxes, with zoom (`50%–300%`), `90°` rotation, multi-page navigation, and bidirectional hover/click synchronization with the line editor.
- **ML Analytics & Model Versioning Dashboard (`/analytics`):** Visualizes active model version, `5-Fold CV Accuracy`, `Macro-F1`, dataset composition (`Seed` vs. `Active Learning`), a per-class precision/recall/F1 table, a `4x4` confusion matrix, measured reading accuracy, version history, and one-click manual retraining.

---

## Repository Structure

```text
glyphledger/
├── .github/workflows/ci.yml        # Parallel GitHub Actions CI (pytest, dotnet test, vitest + vite build)
├── sample-documents/               # Curated test samples auto-seeded on first startup
├── scripts/
│   ├── prepare_seed_dataset.py     # Seed CSV cleaner & deduplicator (495 legacy rows -> 445 clean rows, since edited by hand to 511)
│   └── e2e_smoke_test.py           # Live cross-service integration smoke test (ai-engine + core-api)
├── services/
│   ├── ai-engine/                  # Python 3.14 FastAPI OCR, Vision, Classification & Active Learning service
│   │   ├── app/                    # api/, ocr/, vision/, ml/, extraction/
│   │   ├── data/seed_dataset.csv   # Cleaned & deduplicated training corpus
│   │   ├── tests/                  # pytest unit & API integration suite
│   │   ├── Dockerfile
│   │   └── pyproject.toml
│   └── core-api/                   # .NET 10 Clean Architecture REST API + SignalR Hub
│       ├── src/                    # GlyphLedger.Domain, Application, Infrastructure, Api
│       ├── tests/GlyphLedger.Tests/ # xUnit unit & WebApplicationFactory integration suite
│       ├── Dockerfile
│       └── GlyphLedger.sln
├── web/                            # React 19 + TypeScript + Vite + Tailwind CSS SPA
│   ├── src/                        # api/, components/, context/, hooks/, pages/, types/
│   ├── Dockerfile                  # Multi-stage Node 24 build -> Nginx 1.27 reverse proxy
│   └── nginx.conf
├── docs/API.md                     # API keys, endpoints and signed webhooks
├── docs/DEPLOYMENT.md              # Running, deploying, configuring and backing up the stack
├── docker-compose.yml              # 1-command stack: postgres + ai-engine + core-api + web
└── docker-compose.prod.yml         # Production overlay: HTTPS via Caddy, mandatory secrets
```

---

## Native Local Development (Without Docker)

Every service runs natively on **Windows, macOS, and Linux** using **SQLite** and **ONNX RapidOCR** (no local PostgreSQL or Tesseract installation required):

### Prerequisites
- **.NET 10 SDK** (`dotnet --version`)
- **Python 3.14** with **[`uv`](https://docs.astral.sh/uv/)** (`uv --version`)
- **Node.js 22+ / 24+** (`node --version`)

### 1. Start the Python AI Engine (`http://localhost:8000`)
```bash
cd services/ai-engine
uv sync
uv run uvicorn app.main:app --reload --host 127.0.0.1 --port 8000
```

### 2. Start the .NET 10 Core API (`http://localhost:5080`)
In a second terminal (uses SQLite `glyphledger.db` and seeds `demo@glyphledger.local` / `Demo1234!` automatically in `Development`):
```bash
dotnet run --project services/core-api/src/GlyphLedger.Api
# Or explicitly without launchSettings.json:
# dotnet run --no-launch-profile --project services/core-api/src/GlyphLedger.Api -- --environment Development --urls http://localhost:5080
```

### 3. Start the React 19 Frontend (`http://localhost:5173`)
In a third terminal (`vite.config.ts` proxies `/api` and `/hubs` to `http://localhost:5080`):
```bash
cd web
npm install
npm run dev
```

Open **[http://localhost:5173](http://localhost:5173)** and sign in with `demo@glyphledger.local` / `Demo1234!`.

---

## Running Automated Tests & End-to-End Verification

```bash
# 1. Python AI Engine unit & API suite (pytest)
uv run --project services/ai-engine pytest -v

# 2. .NET 10 Core API unit & WebApplicationFactory integration suite (xUnit)
dotnet test services/core-api/GlyphLedger.sln -p:TreatWarningsAsErrors=true

# 3. React 19 Frontend component tests & production TypeScript/Vite build
npm --prefix web test
npm --prefix web run build

# 4. Live End-to-End Cross-Service Smoke Test (boots live ai-engine + live core-api)
uv run --project services/ai-engine python scripts/e2e_smoke_test.py
```

---

## Deployment

The whole stack runs in Docker, uses only the CPU and needs no external API keys. On a Linux server with a domain, a production overlay adds automatic HTTPS and requires your own secrets:

```bash
cp .env.example .env   # set DOMAIN, JWT_SIGNING_KEY and POSTGRES_PASSWORD
docker compose up -d --build --wait
```

**[docs/DEPLOYMENT.md](docs/DEPLOYMENT.md)** has the full guide: step-by-step server setup, configuration, backup and restore, updates, what to know before going public, and troubleshooting.

---

## License

Released under the [MIT License](LICENSE). Original 2018 internship version preserved on branch `legacy-2018`.
