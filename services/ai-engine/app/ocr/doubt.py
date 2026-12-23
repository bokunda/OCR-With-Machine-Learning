"""Lowers a line's confidence to that of its weakest spot.

RapidOCR scores a line with the mean over its characters. In a long line that hides one badly read character, and a
space the model nearly read but dropped leaves no trace at all ("E NONE" came out as "ENONE" at 99.9%).
"""

from typing import Any

import numpy as np
from rapidocr import RapidOCR

# In the sample documents every dropped space reaches 0.2 and no correctly joined pair exceeds 0.06.
DROPPED_SPACE_MIN = 0.1
# Below this another character is about as likely as the one that was chosen.
WEAK_CHARACTER_MAX = 0.6

_BLANK = 0


def weakest_spot(probabilities: np.ndarray, space_index: int) -> float:
    """Confidence of the most doubtful spot in one line, or 1.0 without any.

    `probabilities` is the recognizer's (time step, character) output for the line.
    """
    best = probabilities.argmax(axis=1)
    starts = best != _BLANK
    starts[1:] &= best[1:] != best[:-1]
    steps = np.flatnonzero(starts)

    weakest = 1.0
    for step in steps:
        confidence = float(probabilities[step, best[step]])
        if best[step] != space_index and confidence < WEAK_CHARACTER_MAX:
            weakest = min(weakest, confidence)

    for left, right in zip(steps, steps[1:]):
        if space_index in (best[left], best[right]):
            continue
        dropped_space = float(probabilities[left : right + 1, space_index].max())
        if dropped_space >= DROPPED_SPACE_MIN:
            weakest = min(weakest, 1.0 - dropped_space)
    return weakest


class _DoubtAwareDecoder:
    """Stands in for RapidOCR's decoder and adjusts only the scores it returns."""

    def __init__(self, decoder: Any, lowest_kept_score: float) -> None:
        self._decoder = decoder
        self._space_index = decoder.character.index(" ")
        self._lowest_kept_score = lowest_kept_score

    def __call__(self, probabilities: np.ndarray, *args: Any, **kwargs: Any) -> tuple[list[tuple[str, float]], list]:
        lines, words = self._decoder(probabilities, *args, **kwargs)
        adjusted = []
        for (text, score), line_probabilities in zip(lines, probabilities, strict=True):
            # RapidOCR throws away lines that score too low, and a doubtful line must reach the reviewer.
            doubt = max(weakest_spot(line_probabilities, self._space_index), self._lowest_kept_score)
            adjusted.append((text, min(score, doubt)))
        return adjusted, words


def report_weakest_spots(rapid: RapidOCR) -> None:
    """Make `rapid` score lines by their weakest spot instead of the mean alone."""
    recognizer = rapid._load_rec_model()
    # The recognizer normally passes on only the best character per step; the decoder needs all of them.
    recognizer.session.infer_argmax = recognizer.session.__call__
    recognizer.postprocess_op = _DoubtAwareDecoder(recognizer.postprocess_op, rapid.text_score)
