from typing import Any, Literal

from pydantic import BaseModel, Field

DocumentCategory = Literal["Unknown", "IdCard", "Document", "Form", "Invoice"]
TrainableCategory = Literal["IdCard", "Document", "Form", "Invoice"]


class BoundingBox(BaseModel):
    x1: float
    y1: float
    x2: float
    y2: float


class ExplainabilityInfo(BaseModel):
    top_tokens: list[str]
    signals: list[str]


class ClassificationResult(BaseModel):
    predicted_category: DocumentCategory
    confidence: float
    probabilities: dict[str, float]
    model_version: str
    explainability: ExplainabilityInfo


class ClassMetric(BaseModel):
    precision: float
    recall: float
    f1: float
    support: int


class ModelVersionSummary(BaseModel):
    model_version: str
    total_samples: int
    accuracy: float
    macro_f1: float
    trained_at_utc: str


class ModelMetrics(BaseModel):
    model_version: str
    total_samples: int
    seed_samples: int
    active_learning_samples: int
    class_counts: dict[str, int]
    accuracy: float
    macro_f1: float
    labels: list[str]
    per_class: dict[str, ClassMetric]
    confusion_matrix: list[list[int]]
    trained_at_utc: str
    history: list[ModelVersionSummary]


class ActiveLearningSampleResult(BaseModel):
    accepted: bool
    deduplicated: bool
    content_hash: str
    total_active_samples: int
    retrained: bool
    model_version: str


class OcrLineDto(BaseModel):
    line_index: int
    text: str
    confidence: float = Field(ge=0.0, le=1.0)
    bbox: BoundingBox


class TextLine(BaseModel):
    text: str
    bbox: BoundingBox


class TextPage(BaseModel):
    page_number: int
    lines: list[TextLine]


class CodeDto(BaseModel):
    """A QR code or barcode. What the fields mean depends on the kind."""

    format: str
    text: str
    kind: Literal["payment", "fiscal_receipt", "link", "text"]
    fields: dict[str, str] = Field(default_factory=dict)
    problems: list[str] = Field(default_factory=list)
    """Names of the fields whose check digits do not add up."""
    bbox: BoundingBox


class TableDto(BaseModel):
    """A table as rows of cells. A cell lists the line_index of every line in it, so it never copies their text."""

    bbox: BoundingBox
    rows: list[list[list[int]]]


class PageAnalysis(BaseModel):
    page_number: int
    width: int
    height: int
    rendered_png_base64: str | None = None
    lines: list[OcrLineDto]
    faces: list[BoundingBox]
    codes: list[CodeDto] = Field(default_factory=list)
    tables: list[TableDto] = Field(default_factory=list)


class AnalyzeResponse(BaseModel):
    page_count: int
    pages: list[PageAnalysis]
    full_text: str
    has_face: bool
    face_count: int
    classification: ClassificationResult
    extracted_fields: dict[str, Any]
    ocr_engine_used: str


class ClassifyRequest(BaseModel):
    text: str
    lines: list[str] = Field(default_factory=list)
    has_face: bool = False
    pages: list[TextPage] = Field(default_factory=list)
    """The same lines with their places, which fields of invoices are read from."""
    codes: list[CodeDto] = Field(default_factory=list)
    category: TrainableCategory | None = None
    """The type a person confirmed: fields are read for it instead of the predicted one."""


class ClassifyResponse(BaseModel):
    classification: ClassificationResult
    extracted_fields: dict[str, Any]


class ActiveLearningSampleRequest(BaseModel):
    text: str
    category: TrainableCategory
    has_face: bool = False
    auto_retrain: bool = True
    source: str = Field(default="", max_length=64)


class PageCornersResponse(BaseModel):
    """Four (x, y) corners as fractions of the photo, clockwise from the top left, or null when none are clear."""

    corners: list[tuple[float, float]] | None


class HealthResponse(BaseModel):
    status: str
    model_version: str
    ocr_backends: list[str]
