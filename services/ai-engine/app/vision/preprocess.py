import cv2
import numpy as np


def preprocess_for_ocr(bgr_image: np.ndarray, *, upscale_small: bool = True) -> np.ndarray:
    """Prepare a BGR image for OCR while preserving normalized coordinate geometry."""
    if bgr_image is None or bgr_image.size == 0:
        raise ValueError("Cannot preprocess an empty image.")

    img = bgr_image
    if img.ndim == 2:
        img = cv2.cvtColor(img, cv2.COLOR_GRAY2BGR)
    elif img.shape[2] == 4:
        img = cv2.cvtColor(img, cv2.COLOR_BGRA2BGR)

    h, w = img.shape[:2]
    if upscale_small and max(h, w) < 600:
        img = cv2.resize(img, None, fx=2.0, fy=2.0, interpolation=cv2.INTER_CUBIC)

    gray = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
    contrast_std = float(gray.std())
    if 1.0 <= contrast_std < 35.0:
        lab = cv2.cvtColor(img, cv2.COLOR_BGR2LAB)
        l_chan, a_chan, b_chan = cv2.split(lab)
        clahe = cv2.createCLAHE(clipLimit=1.5, tileGridSize=(8, 8))
        l_enhanced = clahe.apply(l_chan)
        img = cv2.cvtColor(cv2.merge((l_enhanced, a_chan, b_chan)), cv2.COLOR_LAB2BGR)

    return img
