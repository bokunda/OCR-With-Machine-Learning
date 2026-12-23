"""One plain spelling for Serbian: Cyrillic, Latin and Latin without diacritics all become the same text."""

import unicodedata

_LETTERS = {
    "а": "a", "б": "b", "в": "v", "г": "g", "д": "d", "ђ": "dj", "е": "e", "ж": "z", "з": "z", "и": "i",
    "ј": "j", "к": "k", "л": "l", "љ": "lj", "м": "m", "н": "n", "њ": "nj", "о": "o", "п": "p", "р": "r",
    "с": "s", "т": "t", "ћ": "c", "у": "u", "ф": "f", "х": "h", "ц": "c", "ч": "c", "џ": "dz", "ш": "s",
    "đ": "dj", "ß": "ss",
}  # fmt: skip


def _fold_character(character: str) -> str:
    lower = character.lower()
    if lower in _LETTERS:
        return _LETTERS[lower]
    return "".join(c for c in unicodedata.normalize("NFKD", lower) if not unicodedata.combining(c))


def fold_text(text: str) -> str:
    return "".join(map(_fold_character, text))


def fold_with_positions(text: str) -> tuple[str, list[int]]:
    """The folded text, and for each of its characters (and its end) the matching position in the original."""
    folded: list[str] = []
    positions: list[int] = []
    for index, character in enumerate(text):
        plain = _fold_character(character)
        folded.append(plain)
        positions.extend([index] * len(plain))
    positions.append(len(text))
    return "".join(folded), positions
