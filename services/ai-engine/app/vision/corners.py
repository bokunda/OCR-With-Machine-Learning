"""Finds the four corners of a sheet of paper in a photo, so that the photo can be cropped and straightened."""

import cv2
import numpy as np

_WORK_SIZE = 640
_MIN_AREA = 0.15
_MAX_AREA = 0.98


def find_page_corners(bgr_image: np.ndarray) -> list[tuple[float, float]] | None:
    """The corners as fractions of the width and height, clockwise from the top left, or None if nothing is clear."""
    height, width = bgr_image.shape[:2]
    if min(height, width) < 50:
        return None
    scale = min(1.0, _WORK_SIZE / max(height, width))
    small = cv2.resize(bgr_image, None, fx=scale, fy=scale, interpolation=cv2.INTER_AREA)
    # A wide blur hides text and wood grain but keeps the edge of the paper.
    smooth = cv2.bilateralFilter(cv2.medianBlur(small, 7), 9, 50, 50)
    lab = cv2.cvtColor(smooth, cv2.COLOR_BGR2LAB)
    strength = _edge_strength(lab)

    best: np.ndarray | None = None
    best_score = 0.0
    for mask in _masks(lab):
        contours, _ = cv2.findContours(mask, cv2.RETR_LIST, cv2.CHAIN_APPROX_SIMPLE)
        for contour in contours:
            quad = _as_quad(contour, mask.size)
            if quad is None:
                continue
            score = _score(quad, strength, lab)
            if score > best_score:
                best, best_score = quad, score
    if best is None or best_score < 0.35:
        return None
    small_height, small_width = small.shape[:2]
    return [
        (float(np.clip(x / small_width, 0, 1)), float(np.clip(y / small_height, 0, 1))) for x, y in _clockwise(best)
    ]


def _edge_strength(lab: np.ndarray) -> np.ndarray:
    """How sharply colour or brightness changes at each pixel, 0 to 1."""
    channels = [cv2.magnitude(cv2.Sobel(c, cv2.CV_32F, 1, 0), cv2.Sobel(c, cv2.CV_32F, 0, 1)) for c in cv2.split(lab)]
    strongest = np.max(channels, axis=0)
    # A blurred or slightly misplaced side still counts.
    return cv2.dilate(np.clip(strongest / 60, 0, 1), np.ones((7, 7), np.uint8))


def _masks(lab: np.ndarray) -> list[np.ndarray]:
    """Black and white pictures in which the paper is likely to be one shape."""
    close = cv2.getStructuringElement(cv2.MORPH_RECT, (9, 9))
    masks = []
    for channel in cv2.split(lab):
        _, bright = cv2.threshold(channel, 0, 255, cv2.THRESH_BINARY | cv2.THRESH_OTSU)
        for mask in (bright, 255 - bright):
            opened = cv2.morphologyEx(mask, cv2.MORPH_OPEN, close)
            masks.append(cv2.morphologyEx(opened, cv2.MORPH_CLOSE, close))
    for low, high in ((20, 60), (50, 120)):
        edges = np.max([cv2.Canny(channel, low, high) for channel in cv2.split(lab)], axis=0)
        masks.append(cv2.dilate(edges, np.ones((3, 3), np.uint8)))
    return masks


def _as_quad(contour: np.ndarray, image_area: int) -> np.ndarray | None:
    hull = cv2.convexHull(contour)
    area = cv2.contourArea(hull)
    if not _MIN_AREA * image_area < area < _MAX_AREA * image_area:
        return None
    perimeter = cv2.arcLength(hull, closed=True)
    for tolerance in (0.02, 0.04, 0.06, 0.08):
        shape = cv2.approxPolyDP(hull, tolerance * perimeter, closed=True)
        if len(shape) < 4:
            return None
        if len(shape) == 4:
            quad = shape.reshape(4, 2).astype(np.float32)
            is_filled = cv2.contourArea(quad) > 0.9 * area
            return quad if is_filled and all(50 < angle < 130 for angle in _angles(quad)) else None
    return None


def _angles(quad: np.ndarray) -> list[float]:
    angles = []
    for i in range(4):
        a, b = quad[i - 1] - quad[i], quad[(i + 1) % 4] - quad[i]
        cosine = float(a @ b) / max(float(np.linalg.norm(a) * np.linalg.norm(b)), 1e-6)
        angles.append(float(np.degrees(np.arccos(np.clip(cosine, -1, 1)))))
    return angles


def _score(quad: np.ndarray, strength: np.ndarray, lab: np.ndarray) -> float:
    """
    Real sides have an edge along them, with paper on one side and something else on the other. A box printed on the
    page has paper on both. Of two such shapes the bigger one is the sheet.
    """
    height, width = strength.shape
    center = quad.mean(axis=0)
    sides = []
    for i in range(4):
        points = np.linspace(quad[i], quad[(i + 1) % 4], 60)[3:-3]
        x, y = np.clip(points[:, 0], 0, width - 1).astype(int), np.clip(points[:, 1], 0, height - 1).astype(int)
        # Where the sheet runs out of the photo there is no edge to see, which is neither good nor bad.
        margin = 4
        outside = (x < margin) | (y < margin) | (x >= width - margin) | (y >= height - margin)
        side = float(np.where(outside, 0.4, strength[y, x]).mean())
        along = quad[(i + 1) % 4] - quad[i]
        normal = np.array([along[1], -along[0]]) / max(float(np.linalg.norm(along)), 1e-6)
        if normal @ (center - quad[i]) < 0:
            normal = -normal
        inner, outer = (_median_colour(lab, points[~outside] + normal * offset) for offset in (9, -9))
        if inner is not None and outer is not None:
            side *= min(1.0, float(np.linalg.norm(inner - outer)) / 12)
        sides.append(side)
    # Every side has to hold up: three good ones do not make up for one that is not there.
    return (float(np.mean(sides)) * min(sides)) ** 0.5 * (cv2.contourArea(quad) / (width * height)) ** 0.25


def _median_colour(lab: np.ndarray, points: np.ndarray) -> np.ndarray | None:
    height, width = lab.shape[:2]
    x, y = points[:, 0].astype(int), points[:, 1].astype(int)
    inside = (x >= 0) & (y >= 0) & (x < width) & (y < height)
    return np.median(lab[y[inside], x[inside]].astype(np.float32), axis=0) if inside.any() else None


def _clockwise(quad: np.ndarray) -> np.ndarray:
    """From the top left, which is the corner with the smallest x + y."""
    center = quad.mean(axis=0)
    order = np.argsort(np.arctan2(quad[:, 1] - center[1], quad[:, 0] - center[0]))
    ordered = quad[order]
    return np.roll(ordered, -int(ordered.sum(axis=1).argmin()), axis=0)
