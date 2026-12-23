import cv2
import numpy as np
import pytest

from app.vision.corners import find_page_corners

WIDTH, HEIGHT = 900, 1200
SHEET = np.float32([[120, 90], [800, 150], [760, 1100], [70, 1040]])


def _photo(background: tuple[int, int, int], paper: tuple[int, int, int] = (240, 240, 240)) -> np.ndarray:
    page = np.full((1400, 1000, 3), paper, np.uint8)
    for row in range(20):
        cv2.putText(page, "Ugovor o zakupu prostora", (100, 120 + row * 60), cv2.FONT_HERSHEY_SIMPLEX, 1.4, (30, 30, 30), 3)
    # A box printed on the page must not be taken for the page.
    cv2.rectangle(page, (150, 300), (850, 1100), (0, 0, 0), 4)
    matrix = cv2.getPerspectiveTransform(np.float32([[0, 0], [1000, 0], [1000, 1400], [0, 1400]]), SHEET)
    photo = np.full((HEIGHT, WIDTH, 3), background, np.uint8)
    mask = cv2.warpPerspective(np.full(page.shape[:2], 255, np.uint8), matrix, (WIDTH, HEIGHT))
    photo[mask > 127] = cv2.warpPerspective(page, matrix, (WIDTH, HEIGHT))[mask > 127]
    noise = np.random.default_rng(1).normal(0, 4, photo.shape)
    return cv2.GaussianBlur((photo + noise).clip(0, 255).astype(np.uint8), (3, 3), 0)


@pytest.mark.parametrize("background", [(40, 40, 40), (60, 100, 150), (205, 205, 205)])
def test_finds_the_sheet_clockwise_from_the_top_left(background: tuple[int, int, int]):
    corners = find_page_corners(_photo(background))
    assert corners is not None
    assert np.abs(np.array(corners) - SHEET / [WIDTH, HEIGHT]).max() < 0.02


def test_says_so_when_there_is_no_clear_sheet():
    assert find_page_corners(np.full((600, 400, 3), 230, np.uint8)) is None
    noise = np.random.default_rng(2).integers(0, 255, (600, 400, 3), dtype=np.uint8)
    assert find_page_corners(noise) is None
    assert find_page_corners(np.zeros((20, 20, 3), np.uint8)) is None


def test_a_page_that_fills_the_photo_needs_no_crop():
    page = _photo((40, 40, 40))[180:1000, 160:700]
    assert find_page_corners(page) is None or min(np.ptp(np.array(find_page_corners(page)), axis=0)) > 0.9
