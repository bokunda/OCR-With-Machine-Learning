import cv2
import numpy as np
import pytest

from app.schemas import BoundingBox, OcrLineDto
from app.vision.tables import find_tables

WIDTH, HEIGHT = 1000, 1400
HEADING = ["Naziv", "Kol.", "Cena", "Iznos"]
LEFTS = [60, 450, 600, 800]


def _page(rows: list[tuple[int, list[tuple[int, str]]]]) -> tuple[np.ndarray, list[OcrLineDto]]:
    """A page with rows of (top, [(left, text), ...]), and the lines a perfect reader would report for it."""
    image = np.full((HEIGHT, WIDTH, 3), 255, np.uint8)
    lines: list[OcrLineDto] = []
    for top, row in rows:
        for left, text in row:
            cv2.putText(image, text, (left, top + 18), cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 0, 0), 2)
            box = BoundingBox(
                x1=left / WIDTH, y1=top / HEIGHT, x2=(left + 13 * len(text)) / WIDTH, y2=(top + 22) / HEIGHT
            )
            lines.append(OcrLineDto(line_index=len(lines), text=text, confidence=1, bbox=box))
    return image, lines


def _texts(image: np.ndarray, lines: list[OcrLineDto]) -> list[list[list[str]]]:
    return [
        [[" ".join(lines[i].text for i in cell) for cell in row] for row in table.rows]
        for table in find_tables(image, lines)
    ]


def _items(count: int, top: int = 300, step: int = 40) -> list[tuple[int, list[tuple[int, str]]]]:
    rows = [HEADING] + [[f"Artikal {chr(65 + i)}", str(i + 1), "100,00", f"{i + 1}00,00"] for i in range(count)]
    return [(top + i * step, list(zip(LEFTS, row, strict=True))) for i, row in enumerate(rows)]


def test_columns_without_ruled_lines():
    image, lines = _page([(100, [(60, "Ponuda za kancelarijski materijal")]), *_items(3), (600, [(60, "Hvala!")])])
    [table] = _texts(image, lines)
    assert table[0] == HEADING
    assert table[3] == ["Artikal C", "3", "100,00", "300,00"]
    assert len(table) == 4


def test_ruled_cells_keep_wrapped_text_together_and_may_be_empty():
    rows = _items(3, step=80)
    rows[2][1][:] = [(60, "Artikal sa dugim"), (800, "200,00")]
    rows.insert(3, (rows[2][0] + 30, [(60, "nazivom")]))
    image, lines = _page(rows)
    for y in range(290, 290 + 5 * 80, 80):
        cv2.line(image, (50, y), (950, y), (0, 0, 0), 2)
    for x in (50, 440, 590, 790, 950):
        cv2.line(image, (x, 290), (x, 290 + 4 * 80), (0, 0, 0), 2)
    [table] = _texts(image, lines)
    assert len(table) == 4
    assert table[2] == ["Artikal sa dugim nazivom", "", "", "200,00"]


def test_receipt_items_have_their_name_above_the_numbers():
    rows = [(300, list(zip(LEFTS, HEADING, strict=True)))]
    for i, name in enumerate(["KAFA ESPRESSO (KOM) (DJ)", "SOK (KOM) (DJ)", "VODA (KOM) (DJ)"]):
        rows.append((330 + i * 50, [(60, name)]))
        rows.append((355 + i * 50, [(450, "1"), (600, "150.00"), (800, "150.00")]))
    [table] = _texts(*_page(rows))
    assert table[1] == ["KAFA ESPRESSO (KOM) (DJ)", "1", "150.00", "150.00"]
    assert len(table) == 4


@pytest.mark.parametrize("angle", [-1.5, 1.5])
def test_slanted_scan(angle: float):
    image, lines = _page(_items(6))
    matrix = cv2.getRotationMatrix2D((WIDTH / 2, HEIGHT / 2), angle, 1)
    slanted = []
    for line in lines:
        b = line.bbox
        corners = [(b.x1, b.y1), (b.x2, b.y1), (b.x2, b.y2), (b.x1, b.y2)]
        points = np.array([matrix @ (x * WIDTH, y * HEIGHT, 1) for x, y in corners])
        (x1, y1), (x2, y2) = points.min(axis=0), points.max(axis=0)
        box = BoundingBox(x1=x1 / WIDTH, y1=y1 / HEIGHT, x2=x2 / WIDTH, y2=y2 / HEIGHT)
        slanted.append(line.model_copy(update={"bbox": box}))
    [table] = _texts(cv2.warpAffine(image, matrix, (WIDTH, HEIGHT), borderValue=(255, 255, 255)), slanted)
    assert table[6] == ["Artikal F", "6", "100,00", "600,00"]


def test_forms_addresses_and_prose_are_not_tables():
    form = [(300 + i * 40, [(60, "Ime:"), (300, "Ana"), (600, "Telefon:"), (800, "011")]) for i in range(5)]
    addresses = [
        (300, [(60, "Primer doo"), (400, "Kod"), (700, "Ana Primer")]),
        (340, [(60, "Testna 23"), (400, "QR"), (700, "Ulica 16 Stan 20")]),
        (380, [(60, "11000 Beograd"), (400, "IPS"), (700, "34000 Kragujevac")]),
    ]
    prose = [(300 + i * 30, [(60, "Ugovorne strane su saglasne da se 2 primerka cuvaju")]) for i in range(8)]
    for rows in (form, addresses, prose):
        assert _texts(*_page(rows)) == []


def test_a_box_around_text_is_not_a_table():
    image, lines = _page([(300 + i * 40, [(60, "Prezime i ime"), (500, "Drzavljanin")]) for i in range(4)])
    cv2.rectangle(image, (40, 280), (950, 480), (0, 0, 0), 2)
    cv2.line(image, (480, 280), (480, 480), (0, 0, 0), 2)
    assert _texts(image, lines) == []


def test_blank_page_has_no_tables():
    assert find_tables(np.full((200, 200, 3), 255, np.uint8), []) == []
