from contextlib import asynccontextmanager
import os
from pathlib import Path

from fastapi import FastAPI

from app.api.routes import router
from app.ml.classifier import DocumentClassifier
from app.ocr.engine import OcrEngine
from app.vision.face_detector import FaceDetector

_BASE_DATA_DIR = Path(__file__).resolve().parent.parent / "data"


def create_app(
    seed_csv_path: Path | None = None,
    models_dir: Path | None = None,
    active_learning_path: Path | None = None,
) -> FastAPI:
    """Create and configure the GlyphLedger FastAPI AI engine application."""
    resolved_seed = Path(seed_csv_path or os.environ.get("AI_ENGINE_SEED_CSV") or (_BASE_DATA_DIR / "seed_dataset.csv"))
    resolved_models = Path(models_dir or os.environ.get("AI_ENGINE_MODELS_DIR") or (_BASE_DATA_DIR / "models"))
    resolved_active = Path(
        active_learning_path
        or os.environ.get("AI_ENGINE_ACTIVE_LEARNING_PATH")
        or (_BASE_DATA_DIR / "active_learning.jsonl")
    )

    @asynccontextmanager
    async def lifespan(fastapi_app: FastAPI):
        classifier = DocumentClassifier(
            seed_csv_path=resolved_seed,
            models_dir=resolved_models,
            active_learning_path=resolved_active,
        )
        classifier.load_or_train()

        fastapi_app.state.classifier = classifier
        fastapi_app.state.ocr_engine = OcrEngine()
        fastapi_app.state.face_detector = FaceDetector()
        yield

    fastapi_app = FastAPI(
        title="GlyphLedger AI Engine",
        version="0.1.0",
        lifespan=lifespan,
    )
    fastapi_app.include_router(router)
    return fastapi_app


app = create_app()
