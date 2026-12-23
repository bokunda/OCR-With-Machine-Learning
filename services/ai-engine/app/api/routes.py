from collections.abc import Sequence

from fastapi import APIRouter, File, Form, HTTPException, Query, Request, Response, UploadFile
from pydantic import TypeAdapter, ValidationError
from starlette.concurrency import run_in_threadpool

from app.export.searchable_pdf import build_searchable_pdf
from app.extraction.extractor import _KV_SPLIT_RE, extract_fields
from app.extraction.invoice import PlacedLine
from app.ml.classifier import DocumentClassifier
from app.ocr.engine import OcrEngine
from app.ocr.pdf_renderer import MAX_FILE_BYTES, InvalidDocumentError, encode_png_base64, load_document_pages
from app.schemas import (
    ActiveLearningSampleRequest,
    ActiveLearningSampleResult,
    AnalyzeResponse,
    ClassifyRequest,
    ClassifyResponse,
    HealthResponse,
    ModelMetrics,
    PageAnalysis,
    PageCornersResponse,
    TextPage,
    TrainableCategory,
)
from app.vision.codes import outside_codes, read_codes
from app.vision.corners import find_page_corners
from app.vision.face_detector import FaceDetector
from app.vision.tables import find_tables

router = APIRouter()

_TEXT_PAGES = TypeAdapter(list[TextPage])


def _compute_kv_line_ratio(lines: list[str]) -> float:
    if not lines:
        return 0.0
    kv_count = sum(1 for ln in lines if _KV_SPLIT_RE.match(ln))
    return kv_count / len(lines)


def _placed_lines(pages: Sequence[PageAnalysis | TextPage]) -> list[PlacedLine]:
    return [
        PlacedLine(line.text, page.page_number, line.bbox.x1, line.bbox.y1, line.bbox.x2, line.bbox.y2)
        for page in pages
        for line in page.lines
    ]


def _analyze_document_sync(
    file_bytes: bytes,
    filename: str,
    language_hint: str,
    confirmed_category: TrainableCategory | None,
    classifier: DocumentClassifier,
    ocr_engine: OcrEngine,
    face_detector: FaceDetector,
) -> AnalyzeResponse:
    pages_bgr, needs_png_export = load_document_pages(file_bytes, filename)

    page_analyses: list[PageAnalysis] = []
    ocr_engine_used = "rapidocr"
    for page_num, page_bgr in enumerate(pages_bgr, start=1):
        h, w = page_bgr.shape[:2]
        lines, ocr_engine_used = ocr_engine.extract_lines(page_bgr, language_hint=language_hint)
        codes = read_codes(page_bgr)
        faces = outside_codes(face_detector.detect_faces(page_bgr), codes)
        rendered_png = encode_png_base64(page_bgr) if needs_png_export else None
        page_analyses.append(
            PageAnalysis(
                page_number=page_num,
                width=w,
                height=h,
                rendered_png_base64=rendered_png,
                lines=lines,
                faces=faces,
                codes=codes,
                tables=find_tables(page_bgr, lines),
            )
        )

    all_line_texts = [ln.text for page in page_analyses for ln in page.lines]
    full_text = "\n".join(all_line_texts)
    face_count = sum(len(page.faces) for page in page_analyses)
    has_face = face_count > 0
    kv_ratio = _compute_kv_line_ratio(all_line_texts)
    codes = [code for page in page_analyses for code in page.codes]

    classification = classifier.predict(
        full_text,
        has_face=has_face,
        line_count=len(all_line_texts),
        kv_line_ratio=kv_ratio,
        code_kinds={code.kind for code in codes},
    )
    extracted_fields = extract_fields(
        confirmed_category or classification.predicted_category,
        full_text,
        all_line_texts,
        _placed_lines(page_analyses),
        codes,
    )

    return AnalyzeResponse(
        page_count=len(page_analyses),
        pages=page_analyses,
        full_text=full_text,
        has_face=has_face,
        face_count=face_count,
        classification=classification,
        extracted_fields=extracted_fields,
        ocr_engine_used=ocr_engine_used,
    )


def _classify_text_sync(
    payload: ClassifyRequest,
    classifier: DocumentClassifier,
) -> ClassifyResponse:
    effective_lines = payload.lines if payload.lines else [ln.strip() for ln in payload.text.splitlines() if ln.strip()]
    kv_ratio = _compute_kv_line_ratio(effective_lines)

    classification = classifier.predict(
        payload.text,
        has_face=payload.has_face,
        line_count=len(effective_lines),
        kv_line_ratio=kv_ratio,
        code_kinds={code.kind for code in payload.codes},
    )
    extracted_fields = extract_fields(
        payload.category or classification.predicted_category,
        payload.text,
        effective_lines,
        _placed_lines(payload.pages),
        payload.codes,
    )
    return ClassifyResponse(classification=classification, extracted_fields=extracted_fields)


@router.get("/health", response_model=HealthResponse)
async def health(request: Request) -> HealthResponse:
    classifier: DocumentClassifier = request.app.state.classifier
    ocr_engine: OcrEngine = request.app.state.ocr_engine
    metrics = await run_in_threadpool(classifier.get_metrics)
    return HealthResponse(
        status="ok",
        model_version=metrics.model_version,
        ocr_backends=ocr_engine.available_backends(),
    )


@router.post("/v1/analyze", response_model=AnalyzeResponse)
async def analyze_document(
    request: Request,
    file: UploadFile = File(...),
    language_hint: str = Form("auto"),
    category: TrainableCategory | None = Form(None),
) -> AnalyzeResponse:
    # One byte past the cap is enough for load_document_pages to reject an oversized file.
    file_bytes = await file.read(MAX_FILE_BYTES + 1)
    filename = file.filename or "upload"

    classifier: DocumentClassifier = request.app.state.classifier
    ocr_engine: OcrEngine = request.app.state.ocr_engine
    face_detector: FaceDetector = request.app.state.face_detector

    try:
        return await run_in_threadpool(
            _analyze_document_sync,
            file_bytes,
            filename,
            language_hint,
            category,
            classifier,
            ocr_engine,
            face_detector,
        )
    except InvalidDocumentError as exc:
        raise HTTPException(status_code=400, detail=str(exc)) from exc


@router.post("/v1/searchable-pdf")
async def searchable_pdf(file: UploadFile = File(...), pages: UploadFile = File(...)) -> Response:
    """Turn a document and its (possibly corrected) lines into a PDF whose text can be searched and copied."""
    file_bytes = await file.read(MAX_FILE_BYTES + 1)
    try:
        # A file part, because form fields are limited to 1 MB and dense documents can exceed that.
        text_pages = _TEXT_PAGES.validate_json(await pages.read())
        pdf = await run_in_threadpool(build_searchable_pdf, file_bytes, file.filename or "upload", text_pages)
    except ValidationError as exc:
        raise HTTPException(status_code=422, detail="The pages are not valid.") from exc
    except InvalidDocumentError as exc:
        raise HTTPException(status_code=400, detail=str(exc)) from exc
    return Response(pdf, media_type="application/pdf")


def _find_corners_sync(file_bytes: bytes) -> PageCornersResponse:
    if file_bytes.startswith(b"%PDF"):
        raise InvalidDocumentError("A photo is needed, not a PDF.")
    pages, _ = load_document_pages(file_bytes, "photo.jpg")
    return PageCornersResponse(corners=find_page_corners(pages[0]))


@router.post("/v1/page-corners", response_model=PageCornersResponse)
async def page_corners(file: UploadFile = File(...)) -> PageCornersResponse:
    """Suggest where the sheet of paper is in a photo. Nothing is stored."""
    try:
        return await run_in_threadpool(_find_corners_sync, await file.read(MAX_FILE_BYTES + 1))
    except InvalidDocumentError as exc:
        raise HTTPException(status_code=400, detail=str(exc)) from exc


@router.post("/v1/classify", response_model=ClassifyResponse)
async def classify_text(request: Request, payload: ClassifyRequest) -> ClassifyResponse:
    classifier: DocumentClassifier = request.app.state.classifier
    return await run_in_threadpool(_classify_text_sync, payload, classifier)


@router.post("/v1/active-learning/samples", response_model=ActiveLearningSampleResult)
async def add_active_learning_sample(
    request: Request,
    payload: ActiveLearningSampleRequest,
) -> ActiveLearningSampleResult:
    classifier: DocumentClassifier = request.app.state.classifier
    return await run_in_threadpool(
        classifier.add_active_learning_sample,
        payload.text,
        payload.category,
        payload.has_face,
        payload.auto_retrain,
        payload.source,
    )


@router.delete("/v1/active-learning/samples", response_model=ModelMetrics)
async def remove_active_learning_samples(
    request: Request,
    source: str = Query(min_length=1, max_length=64),
) -> ModelMetrics:
    classifier: DocumentClassifier = request.app.state.classifier
    return await run_in_threadpool(classifier.remove_active_learning_samples, source)


@router.post("/v1/train", response_model=ModelMetrics)
async def train_model(request: Request) -> ModelMetrics:
    classifier: DocumentClassifier = request.app.state.classifier
    return await run_in_threadpool(classifier.train_and_evaluate)


@router.get("/v1/metrics", response_model=ModelMetrics)
async def get_metrics(request: Request) -> ModelMetrics:
    classifier: DocumentClassifier = request.app.state.classifier
    return await run_in_threadpool(classifier.get_metrics)
