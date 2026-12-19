from pathlib import Path
import threading

import cv2
import numpy as np

from app.schemas import BoundingBox


def _clamp01(value: float) -> float:
    return max(0.0, min(1.0, float(value)))


def _iou(box_a: tuple[int, int, int, int], box_b: tuple[int, int, int, int]) -> float:
    ax1, ay1, ax2, ay2 = box_a
    bx1, by1, bx2, by2 = box_b
    inter_x1 = max(ax1, bx1)
    inter_y1 = max(ay1, by1)
    inter_x2 = min(ax2, bx2)
    inter_y2 = min(ay2, by2)
    inter_w = max(0, inter_x2 - inter_x1)
    inter_h = max(0, inter_y2 - inter_y1)
    inter_area = inter_w * inter_h
    if inter_area == 0:
        return 0.0
    area_a = max(0, ax2 - ax1) * max(0, ay2 - ay1)
    area_b = max(0, bx2 - bx1) * max(0, by2 - by1)
    union_area = area_a + area_b - inter_area
    return inter_area / union_area if union_area > 0 else 0.0


class FaceDetector:
    """Local CPU OpenCV Haar-cascade face detector with CLAHE and IoU deduplication."""

    def __init__(self) -> None:
        cascades_dir = Path(cv2.data.haarcascades)
        default_path = cascades_dir / "haarcascade_frontalface_default.xml"
        alt2_path = cascades_dir / "haarcascade_frontalface_alt2.xml"

        self._default_cascade = cv2.CascadeClassifier(str(default_path))
        self._alt2_cascade = cv2.CascadeClassifier(str(alt2_path))
        if self._default_cascade.empty() or self._alt2_cascade.empty():
            raise RuntimeError(f"Failed to load OpenCV Haar cascades from {cascades_dir}")

        self._lock = threading.Lock()

    def detect_faces(self, bgr_image: np.ndarray) -> list[BoundingBox]:
        if bgr_image is None or bgr_image.size == 0:
            return []

        h, w = bgr_image.shape[:2]
        if h == 0 or w == 0:
            return []

        gray = cv2.cvtColor(bgr_image, cv2.COLOR_BGR2GRAY) if bgr_image.ndim == 3 else bgr_image
        clahe = cv2.createCLAHE(clipLimit=2.0, tileGridSize=(8, 8))
        equalized = clahe.apply(gray)

        with self._lock:
            rects_default = self._default_cascade.detectMultiScale(
                equalized, scaleFactor=1.1, minNeighbors=5, minSize=(32, 32)
            )
            rects_alt2 = self._alt2_cascade.detectMultiScale(
                equalized, scaleFactor=1.1, minNeighbors=5, minSize=(32, 32)
            )

        candidates: list[tuple[int, int, int, int]] = []
        for rects in (rects_default, rects_alt2):
            if len(rects) == 0:
                continue
            for x, y, fw, fh in rects:
                candidates.append((int(x), int(y), int(x + fw), int(y + fh)))

        # Keep larger boxes first when deduplicating overlapping cascade detections.
        candidates.sort(key=lambda b: (b[2] - b[0]) * (b[3] - b[1]), reverse=True)
        kept: list[tuple[int, int, int, int]] = []
        for box in candidates:
            if any(_iou(box, existing) > 0.35 for existing in kept):
                continue
            kept.append(box)

        return [
            BoundingBox(
                x1=_clamp01(x1 / w),
                y1=_clamp01(y1 / h),
                x2=_clamp01(x2 / w),
                y2=_clamp01(y2 / h),
            )
            for x1, y1, x2, y2 in kept
        ]
