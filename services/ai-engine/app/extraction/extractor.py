from collections import Counter
import re
from collections.abc import Sequence
from typing import Any

from app.extraction.invoice import PlacedLine, extract_invoice, lines_without_places
from app.ml.normalizer import STOPWORDS, normalize_text
from app.schemas import CodeDto

# OCR often drops spaces ("DOB08/31/1978", "March10,2026"), so numeric dates may directly follow a letter.
_DATE_RE = re.compile(
    r"(?:(?<!\d)(?:"
    r"\d{4}-\d{2}-\d{2}"
    r"|\d{2}[./-]\d{2}[./-]\d{4}"
    r")(?!\d)"
    r"|\b(?:Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|Jun(?:e)?|"
    r"Jul(?:y)?|Aug(?:ust)?|Sep(?:tember)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?)"
    r"\s*\d{1,2},\s*\d{4}\b"
    r")",
    re.IGNORECASE,
)
_EMAIL_RE = re.compile(r"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")
_URL_RE = re.compile(r"(?:https?://|www\.)[^\s<>\"']+")
_PHONE_RE = re.compile(
    r"(?<!\d)(?:\+\d{1,3}[\s.-]?)?(?:\(\d{2,4}\)|\d{2,4})[\s.-]\d{3,4}[\s.-]\d{3,4}(?!\d)"
)
_MONEY_RE = re.compile(
    r"(?:[$€£]\s?\d[\d.,]*(?:\s?(?:USD|EUR|RSD|GBP))?"
    r"|\b(?:USD|EUR|RSD|GBP)\s?\d[\d.,]*"
    r"|\b\d[\d.,]*\s?(?:USD|EUR|RSD|GBP)\b)"
)

_ID_CODE_RE = re.compile(r"\b(?=[A-Z0-9-]*\d)[A-Z0-9-]{6,15}\b")
_KV_SPLIT_RE = re.compile(r"^\s*([^:\n]{2,40}?)\s*(?::(?!//)|\s-\s)\s*(.+?)\s*$")

_PLACEHOLDER_TOKENS = frozenset({"number", "httpaddr", "emailaddr", "dollar", "euro"})


def _dedupe(items: list[str]) -> list[str]:
    seen: set[str] = set()
    out: list[str] = []
    for item in items:
        cleaned = item.strip()
        if cleaned and cleaned not in seen:
            seen.add(cleaned)
            out.append(cleaned)
    return out


def _extract_common_entities(full_text: str) -> dict[str, list[str]]:
    dates = _dedupe(_DATE_RE.findall(full_text))
    emails = _dedupe(_EMAIL_RE.findall(full_text))
    urls = _dedupe(_URL_RE.findall(full_text))
    phone_numbers = _dedupe(_PHONE_RE.findall(full_text))
    monetary_amounts = _dedupe(_MONEY_RE.findall(full_text))
    return {
        "dates": dates,
        "emails": emails,
        "urls": urls,
        "phone_numbers": phone_numbers,
        "monetary_amounts": monetary_amounts,
    }


def _match_labeled_value(lines: list[str], labels: tuple[str, ...]) -> str | None:
    pattern = re.compile(
        r"^\s*(?:" + "|".join(re.escape(lbl) for lbl in labels) + r")\s*[:\-]\s*(.+?)\s*$",
        re.IGNORECASE,
    )
    for line in lines:
        m = pattern.match(line)
        if m:
            return m.group(1).strip()
    return None


def _match_labeled_date(lines: list[str], labels: tuple[str, ...]) -> str | None:
    """Return the date after a label, even when the separator or space between them is missing."""
    pattern = re.compile(
        r"^\s*(?:" + "|".join(re.escape(lbl) for lbl in labels) + r")\s*[:.\-]?\s*(" + _DATE_RE.pattern + r")",
        re.IGNORECASE,
    )
    for line in lines:
        m = pattern.match(line)
        if m:
            return m.group(1)
    return _match_labeled_value(lines, labels)


def _match_unseparated_id_number(lines: list[str], labels: tuple[str, ...]) -> str | None:
    """Match "ID123456789" or "ID 123 456 789", where no colon follows the label."""
    pattern = re.compile(
        r"^\s*(?:" + "|".join(re.escape(lbl) for lbl in labels) + r")\s*(\d[A-Z0-9]*(?:[ -]\d[A-Z0-9]*)*)\s*$",
        re.IGNORECASE,
    )
    for line in lines:
        m = pattern.match(line)
        if m and len(m.group(1)) >= 6 and not _DATE_RE.search(m.group(1)):
            return m.group(1).upper()
    return None


def _extract_id_card(full_text: str, lines: list[str], dates: list[str]) -> dict[str, Any]:
    full_name = _match_labeled_value(lines, ("Full Name", "Name", "Ime i prezime"))
    if not full_name:
        given = _match_labeled_value(lines, ("Given Name", "Given Names", "Ime"))
        surname = _match_labeled_value(lines, ("Surname", "Prezime", "Last Name"))
        if given and surname:
            full_name = f"{given} {surname}"
        elif given or surname:
            full_name = given or surname

    number_labels = ("Document No", "Doc No", "ID No", "Lic", "DL", "ID", "No", "Br", "Broj")
    doc_num = _match_labeled_value(lines, number_labels)
    if doc_num:
        code_match = _ID_CODE_RE.search(doc_num.upper())
        if code_match:
            doc_num = code_match.group(0)
    else:
        doc_num = _match_unseparated_id_number(lines, number_labels)
    if not doc_num:
        # Drop dates first so that "Expires08/31/2021" does not yield "EXPIRES08".
        # Fewer than 4 digits is more likely a stamp such as "AUG-78" than a document number.
        candidates = _ID_CODE_RE.findall(_DATE_RE.sub(" ", full_text).upper())
        doc_num = next((code for code in candidates if sum(ch.isdigit() for ch in code) >= 4), None)

    dob_raw = _match_labeled_date(lines, ("Date of Birth", "DOB", "Datum rođenja", "Datum rodjenja", "Datum"))
    dob: str | None = None
    if dob_raw:
        m = _DATE_RE.search(dob_raw)
        dob = m.group(0) if m else dob_raw
    elif dates:
        dob = dates[0]

    expiry_raw = _match_labeled_date(
        lines,
        (
            "Expiry Date",
            "Expiration Date",
            "Date of Expiry",
            "Expires",
            "Expiry",
            "Exp",
            "Valid Until",
            "Važi do",
        ),
    )
    expiry: str | None = None
    if expiry_raw:
        m = _DATE_RE.search(expiry_raw)
        expiry = m.group(0) if m else expiry_raw
    elif len(dates) > 1:
        expiry = dates[-1]

    return {
        "document_type": "Identification Document",
        "full_name": full_name,
        "document_number": doc_num,
        "date_of_birth": dob,
        "expiry_date": expiry,
        "dates_found": dates,
    }


def _extract_form(lines: list[str], full_text: str, entities: dict[str, list[str]]) -> dict[str, Any]:
    effective_lines = lines if lines else [ln.strip() for ln in full_text.splitlines() if ln.strip()]
    form_title = next((ln.strip() for ln in effective_lines if ln.strip()), "")

    kv_pairs: list[dict[str, str]] = []
    for line in effective_lines:
        m = _KV_SPLIT_RE.match(line)
        if m:
            key = m.group(1).strip()
            val = m.group(2).strip()
            if 2 <= len(key) <= 40 and val:
                kv_pairs.append({"key": key, "value": val})
                if len(kv_pairs) >= 15:
                    break

    return {
        "form_title": form_title,
        "key_value_pairs": kv_pairs,
        "dates": entities["dates"],
        "emails": entities["emails"],
        "phone_numbers": entities["phone_numbers"],
        "monetary_amounts": entities["monetary_amounts"],
    }


def _extract_document(lines: list[str], full_text: str, entities: dict[str, list[str]]) -> dict[str, Any]:
    effective_lines = [ln.strip() for ln in (lines or full_text.splitlines()) if ln.strip()]
    title_guess = next((ln for ln in effective_lines if len(ln) >= 2), "")
    word_count = len(full_text.split())
    line_count = len(lines) if lines else len(effective_lines)
    estimated_reading_time_sec = max(1, round(word_count / 3.33)) if word_count > 0 else 0

    normalized_tokens = [
        tok
        for tok in normalize_text(full_text).split()
        if tok not in _PLACEHOLDER_TOKENS and tok not in STOPWORDS
    ]
    top_keywords = [tok for tok, _ in Counter(normalized_tokens).most_common(6)]

    return {
        "title_guess": title_guess,
        "word_count": word_count,
        "line_count": line_count,
        "estimated_reading_time_sec": estimated_reading_time_sec,
        "emails": entities["emails"],
        "urls": entities["urls"],
        "dates": entities["dates"],
        "monetary_amounts": entities["monetary_amounts"],
        "top_keywords": top_keywords,
    }


def extract_fields(
    category: str,
    full_text: str,
    lines: list[str],
    placed_lines: list[PlacedLine] | None = None,
    codes: Sequence[CodeDto] = (),
) -> dict[str, Any]:
    """Extract category-specific structured fields from OCR text and lines."""
    if category == "Invoice":
        return extract_invoice(placed_lines or lines_without_places(lines or full_text.splitlines()), codes)
    entities = _extract_common_entities(full_text)
    if category == "IdCard":
        return _extract_id_card(full_text, lines, entities["dates"])
    if category == "Form":
        return _extract_form(lines, full_text, entities)
    return _extract_document(lines, full_text, entities)
