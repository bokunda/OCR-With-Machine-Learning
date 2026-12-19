from typing import Literal

from pydantic import BaseModel

DocumentCategory = Literal["Unknown", "IdCard", "Document", "Form"]
TrainableCategory = Literal["IdCard", "Document", "Form"]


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
