"""Finding tables on a page: from their ruled lines, or from text that lines up in columns."""

import re
from collections.abc import Sequence
from dataclasses import dataclass

import cv2
import numpy as np

from app.schemas import BoundingBox, OcrLineDto, TableDto
from app.vision.geometry import clamp01

_MAX_SKEW_DEGREES = 3.0
_SKEW_SIDE = 700
_MIN_RULED_SHARE = 0.4
"""How much of the table's length a ruled line must cover to divide it."""


@dataclass(frozen=True)
class _Cell:
    """A recognized line, in pixels of the straightened page."""

    index: int
    text: str
    x1: float
    y1: float
    x2: float
    y2: float

    @property
    def middle_x(self) -> float:
        return (self.x1 + self.x2) / 2

    @property
    def middle_y(self) -> float:
        return (self.y1 + self.y2) / 2


def _estimate_skew(gray: np.ndarray) -> float:
    """The rotation, in degrees, at which rows of text give the sharpest horizontal profile."""
    scale = _SKEW_SIDE / max(gray.shape)
    small = cv2.resize(gray, None, fx=scale, fy=scale, interpolation=cv2.INTER_AREA) if scale < 1 else gray
    ink = cv2.adaptiveThreshold(small, 1, cv2.ADAPTIVE_THRESH_MEAN_C, cv2.THRESH_BINARY_INV, 25, 15)
    if not ink.any():
        return 0.0
    height, width = ink.shape
    ys, xs = np.nonzero(ink)

    def sharpness(angle: float) -> float:
        rows = np.round(ys - (xs - width / 2) * np.tan(np.radians(angle))).astype(int)
        profile = np.bincount(np.clip(rows, 0, height - 1), minlength=height).astype(float)
        return float(np.sum(np.diff(profile) ** 2))

    angles = np.arange(-_MAX_SKEW_DEGREES, _MAX_SKEW_DEGREES + 0.01, 0.25)
    best = float(max(angles, key=sharpness))
    # Straight pages stay untouched unless a rotation is clearly better, and at the limit it is a photo, not a slant.
    return best if abs(best) < _MAX_SKEW_DEGREES and sharpness(best) > 1.1 * sharpness(0.0) else 0.0


def _positions(mask: np.ndarray, axis: int, length: int) -> list[int]:
    """Where ruled lines stand: the middles of the runs in which enough of the length is inked."""
    covered = (mask > 0).sum(axis=axis) >= _MIN_RULED_SHARE * length
    edges = np.flatnonzero(np.diff(np.concatenate(([0], covered.astype(np.int8), [0]))))
    return [int((start + end - 1) / 2) for start, end in zip(edges[::2], edges[1::2], strict=True)]


def _ruled_grids(gray: np.ndarray) -> list[tuple[list[int], list[int]]]:
    """Column and row borders of every grid drawn on the page."""
    height, width = gray.shape
    ink = cv2.adaptiveThreshold(gray, 255, cv2.ADAPTIVE_THRESH_MEAN_C, cv2.THRESH_BINARY_INV, 31, 12)
    horizontal = cv2.morphologyEx(ink, cv2.MORPH_OPEN, np.ones((1, max(width // 30, 20)), np.uint8))
    vertical = cv2.morphologyEx(ink, cv2.MORPH_OPEN, np.ones((max(height // 70, 15), 1), np.uint8))
    # Thickened, so that a slightly wavy or broken line counts as one.
    horizontal = cv2.dilate(horizontal, np.ones((5, 9), np.uint8))
    vertical = cv2.dilate(vertical, np.ones((9, 5), np.uint8))

    grids: list[tuple[list[int], list[int]]] = []
    count, _, stats, _ = cv2.connectedComponentsWithStats(cv2.bitwise_or(horizontal, vertical))
    for x, y, w, h, _ in stats[1:count]:
        if w < 0.15 * width or h < 0.015 * height:
            continue
        columns = [x + p for p in _positions(vertical[y : y + h, x : x + w], 0, h)]
        rows = [y + p for p in _positions(horizontal[y : y + h, x : x + w], 1, w)]
        if len(columns) >= 2 and len(rows) >= 2:
            # Tables are often open at the sides.
            columns = ([x] if columns[0] - x > 0.02 * width else []) + columns
            columns += [x + w] if x + w - columns[-1] > 0.02 * width else []
            grids.append((columns, rows))
    return grids


def _text_rows(cells: Sequence[_Cell]) -> list[list[_Cell]]:
    """Cells whose middles are at the same height, from top to bottom, each row from left to right."""
    rows: list[list[_Cell]] = []
    for cell in sorted(cells, key=lambda c: c.middle_y):
        if rows:
            middle = float(np.mean([c.middle_y for c in rows[-1]]))
            height = float(np.mean([c.y2 - c.y1 for c in rows[-1]]))
            if cell.middle_y - middle < 0.5 * max(height, cell.y2 - cell.y1):
                rows[-1].append(cell)
                continue
        rows.append([cell])
    return [sorted(row, key=lambda c: c.x1) for row in rows]


def _band(cell: _Cell, borders: Sequence[float]) -> int:
    """
    The column a cell covers most, or, when it runs over several, the one it starts in. Borders are the columns' left
    edges and the last one's right edge.
    """
    overlaps = [min(cell.x2, right) - max(cell.x1, left) for left, right in zip(borders, borders[1:], strict=False)]
    width = cell.x2 - cell.x1
    if max(overlaps) < 0.75 * width:
        return next((i for i, overlap in enumerate(overlaps) if overlap > 0.05 * width), 0)
    return int(np.argmax(overlaps))


def _is_number(text: str) -> bool:
    """Amounts, quantities, percentages and codes, but not an address that has a number in it."""
    letters_and_digits = [c for c in text if c.isalnum()]
    return sum(c.isdigit() for c in letters_and_digits) > 0.6 * max(len(letters_and_digits), 1)


def _merge_wrapped_rows(rows: list[list[_Cell]], borders: Sequence[float]) -> list[list[list[_Cell]]]:
    """
    One table row per text row, with two exceptions: text alone in its row, close under the last one, continues it, and
    a name printed above its numbers, as receipts do, belongs with them.
    """
    placed: list[list[list[_Cell]]] = []
    for row in rows:
        placed.append([[] for _ in borders[1:]])
        for cell in row:
            placed[-1][_band(cell, borders)].append(cell)
    of_numbers = [columns for columns in placed if sum(map(bool, columns)) >= 2]
    names_stand_above = sum(not columns[0] for columns in of_numbers) >= 0.5 * max(len(of_numbers), 1)

    table: list[list[list[_Cell]]] = []
    bottom = 0.0
    for row, columns in zip(rows, placed, strict=True):
        filled = [i for i, column in enumerate(columns) if column]
        top = min(cell.y1 for cell in row)
        is_continuation = (
            len(filled) == 1
            and not names_stand_above
            and bool(table)
            and bool(table[-1][filled[0]])
            and top - bottom < 0.6 * (row[0].y2 - row[0].y1)
            and not _is_number(row[0].text)
            and not _is_number(table[-1][filled[0]][-1].text)
        )
        is_under_its_name = bool(table) and 0 not in filled and len(filled) >= 2 and not any(table[-1][1:])
        if is_continuation:
            table[-1][filled[0]].extend(columns[filled[0]])
        elif is_under_its_name:
            table[-1][1:] = columns[1:]
        else:
            table.append(columns)
        bottom = max(cell.y2 for cell in row)
    return table


def _looks_like_form(cells: Sequence[_Cell]) -> bool:
    """Boxes with "Name:" labels are forms and payment slips."""
    return sum(cell.text.rstrip().endswith(":") for cell in cells) > 0.15 * len(cells)


def _ruled_table(
    columns: list[int], rows: list[int], cells: Sequence[_Cell]
) -> tuple[list[list[list[_Cell]]], list[_Cell]] | None:
    inside = [
        c for c in cells if columns[0] <= c.middle_x <= columns[-1] and rows[0] <= c.middle_y <= rows[-1]
    ]
    if len(columns) < 3 or not inside or _looks_like_form(inside):
        return None
    # A frame with columns but no rows can be any box on the page; what is in it must read like a table.
    has_row_lines = len(rows) >= 4
    if not has_row_lines and not _reads_like_table(_text_rows(inside)):
        return None

    table: list[list[list[_Cell]]] = []
    # Without lines between the rows, the text tells them apart.
    for top, bottom in zip(rows, rows[1:], strict=False):
        band = [c for c in inside if top <= c.middle_y < bottom]
        if has_row_lines:
            row: list[list[_Cell]] = [[] for _ in columns[1:]]
            for cell in sorted(band, key=lambda c: (c.y1, c.x1)):
                row[_band(cell, columns)].append(cell)
            table.append(row)
        else:
            table.extend(_merge_wrapped_rows(_text_rows(band), columns))
    return table, inside


def _aligned_tables(cells: Sequence[_Cell]) -> list[tuple[list[list[list[_Cell]]], list[_Cell]]]:
    """Runs of rows with three or more texts that stand in the same columns."""
    rows = _text_rows(cells)
    tables: list[tuple[list[list[list[_Cell]]], list[_Cell]]] = []
    start = 0
    while start < len(rows):
        if len(rows[start]) < 3:
            start += 1
            continue

        run = [rows[start]]
        last_full = 0
        for row in rows[start + 1 :]:
            height = float(np.median([c.y2 - c.y1 for c in run[-1]]))
            if min(c.y1 for c in row) - max(c.y2 for c in run[-1]) > 2.5 * height:
                break
            run.append(row)
            if len(row) >= 3:
                last_full = len(run) - 1
            elif len(run) - 1 - last_full >= 2:
                break
        run = run[: last_full + 1]
        borders = _column_borders([row for row in run if len(row) >= 3])
        inside = [cell for row in run for cell in row]
        if borders is not None and _reads_like_table(run) and not _looks_like_form(inside):
            tables.append((_merge_wrapped_rows(run, borders), inside))
            start += len(run)
        else:
            start += 1
    return tables


def _column_borders(full_rows: list[list[_Cell]]) -> list[float] | None:
    """Texts that overlap from row to row share a column. There must be at least three such columns, mostly filled."""
    if len(full_rows) < 2:
        return None
    spans: list[list[float]] = []
    for cell in sorted((c for row in full_rows for c in row), key=lambda c: c.x1):
        if spans and cell.x1 < spans[-1][1]:
            spans[-1][1] = max(spans[-1][1], cell.x2)
        else:
            spans.append([cell.x1, cell.x2])
    filled = sum(len(row) for row in full_rows) / (len(full_rows) * len(spans))
    if len(spans) < 3 or filled < 0.55:
        return None
    between = [(left[1] + right[0]) / 2 for left, right in zip(spans, spans[1:], strict=False)]
    return [spans[0][0], *between, spans[-1][1]]


def _reads_like_table(run: list[list[_Cell]]) -> bool:
    """A heading without numbers over rows that have them, or several rows of numbers."""

    full = [row for row in run if len(row) >= 3]
    if not full:
        return False
    has_heading = sum(bool(re.search(r"\d", cell.text)) for cell in full[0]) <= 0.25 * len(full[0])
    body = full[1:] if has_heading else full
    with_numbers = [row for row in body if sum(_is_number(cell.text) for cell in row) >= 0.4 * len(row)]
    return len(with_numbers) >= (1 if has_heading else 3)


def find_tables(bgr_image: np.ndarray, lines: Sequence[OcrLineDto]) -> list[TableDto]:
    """Tables from top to bottom. Cells name the recognized lines they hold, so corrected text shows up in them too."""
    if len(lines) < 4:
        return []
    height, width = bgr_image.shape[:2]
    gray = cv2.cvtColor(bgr_image, cv2.COLOR_BGR2GRAY)
    skew = _estimate_skew(gray)
    matrix = cv2.getRotationMatrix2D((width / 2, height / 2), skew, 1.0)
    if skew:
        gray = cv2.warpAffine(gray, matrix, (width, height), borderMode=cv2.BORDER_REPLICATE)

    cells: list[_Cell] = []
    for line in lines:
        box = line.bbox
        middle = matrix @ np.array([(box.x1 + box.x2) / 2 * width, (box.y1 + box.y2) / 2 * height, 1.0])
        # The box of a slanted line is taller than its letters.
        half_width = (box.x2 - box.x1) * width / 2
        slant = 2 * half_width * abs(np.tan(np.radians(skew)))
        half_height = max((box.y2 - box.y1) * height - slant, 0.4 * (box.y2 - box.y1) * height) / 2
        cells.append(
            _Cell(
                line.line_index,
                line.text,
                float(middle[0] - half_width),
                float(middle[1] - half_height),
                float(middle[0] + half_width),
                float(middle[1] + half_height),
            )
        )

    found: list[tuple[list[list[list[_Cell]]], list[_Cell]]] = []
    free = cells
    for columns, rows in _ruled_grids(gray):
        table = _ruled_table(columns, rows, free)
        if table is not None and _is_worth_keeping(table[0]):
            found.append(table)
            taken = {cell.index for cell in table[1]}
            free = [cell for cell in free if cell.index not in taken]
    found += [table for table in _aligned_tables(free) if _is_worth_keeping(table[0])]

    boxes = {line.line_index: line.bbox for line in lines}
    tables = [_to_dto(table, [boxes[cell.index] for cell in inside]) for table, inside in found]
    return sorted(tables, key=lambda table: table.bbox.y1)


def _is_worth_keeping(table: list[list[list[_Cell]]]) -> bool:
    filled_rows = [row for row in table if any(row)]
    filled = sum(bool(cell) for row in filled_rows for cell in row)
    columns = sum(any(row[i] for row in filled_rows) for i in range(len(table[0]))) if table else 0
    return len(filled_rows) >= 2 and columns >= 2 and filled >= max(4, 0.35 * len(filled_rows) * columns)


def _to_dto(table: list[list[list[_Cell]]], boxes: list[BoundingBox]) -> TableDto:
    rows = [row for row in table if any(row)]
    used = [i for i in range(len(rows[0])) if any(row[i] for row in rows)]
    return TableDto(
        bbox=BoundingBox(
            x1=clamp01(min(b.x1 for b in boxes)),
            y1=clamp01(min(b.y1 for b in boxes)),
            x2=clamp01(max(b.x2 for b in boxes)),
            y2=clamp01(max(b.y2 for b in boxes)),
        ),
        rows=[[[cell.index for cell in row[i]] for i in used] for row in rows],
    )
