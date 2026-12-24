"""Fields of invoices, bills and receipts, read from where their labels stand on the page."""

import re
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from datetime import date, timedelta
from decimal import Decimal
from functools import cached_property
from itertools import combinations

from app.ml.folding import fold_text, fold_with_positions
from app.schemas import CodeDto
from app.vision.codes import account_is_valid, format_account


@dataclass(frozen=True)
class PlacedLine:
    """A line of text and its place on the page, in fractions of the page size."""

    text: str
    page: int
    x1: float
    y1: float
    x2: float
    y2: float

    @cached_property
    def folded(self) -> tuple[str, list[int]]:
        return fold_with_positions(self.text)

    @property
    def height(self) -> float:
        return max(self.y2 - self.y1, 0.004)

    @property
    def middle(self) -> float:
        return (self.y1 + self.y2) / 2


def lines_without_places(texts: Sequence[str]) -> list[PlacedLine]:
    """When only text is known, every line gets the full width and the next line is the one below it."""
    step = 1 / max(len(texts), 1)
    return [PlacedLine(text, 1, 0, i * step, 1, (i + 0.8) * step) for i, text in enumerate(texts)]


# --- Values ---------------------------------------------------------------------------------------------------------

_AMOUNT = r"\d{1,3}(?:([ .,'])\d{3})(?:\1\d{3})*(?:[.,]\d{2})?(?![\d])|\d+[.,]\d{2}(?![\d])"
_AMOUNT_RE = re.compile(rf"(?<![\d.,/-])(?:{_AMOUNT})(?!\s?%)(?![./-]\d)")
_CURRENCIES = (
    ("RSD", re.compile(r"\brsd\b|\bdin(?:ara)?\b")),
    ("EUR", re.compile(r"€|\beur(?:a|o)?\b|\bevra\b")),
    ("USD", re.compile(r"\$|\busd\b")),
    ("GBP", re.compile(r"£|\bgbp\b")),
)


def parse_amount(text: str) -> Decimal | None:
    """ "4.321,00", "120 000,00", "4,321.00" and "4321.00" are all plain numbers."""
    text = text.replace(" ", "").replace("'", "")
    decimals = re.search(r"[.,](\d{2})$", text)
    whole = re.sub(r"[.,]", "", text[: decimals.start()] if decimals else text)
    if not whole.isdigit():
        return None
    return Decimal(f"{whole}.{decimals.group(1) if decimals else '00'}")


def _amounts(text: str) -> list[Decimal]:
    found: list[Decimal] = []
    for match in _AMOUNT_RE.finditer(text):
        # In "1 1 120 000,00" the columns have run together, so where the number starts is a guess.
        if match.group(1) == " " and re.search(r"(?:^|\D)\d{1,3} $", text[: match.start()]):
            continue
        amount = parse_amount(match.group(0))
        if amount is not None:
            found.append(amount)
    return found


_MONTHS = {
    "jan": 1, "feb": 2, "mar": 3, "apr": 4, "maj": 5, "may": 5, "jun": 6, "jul": 7, "avg": 8, "aug": 8,
    "sep": 9, "okt": 10, "oct": 10, "nov": 11, "dec": 12,
}  # fmt: skip
_MONTH = r"(jan|feb|mar|apr|maj|may|jun|jul|avg|aug|sep|okt|oct|nov|dec)[a-z]*"
_DATE_RES: tuple[tuple[re.Pattern[str], str], ...] = (
    (re.compile(r"(?<!\d)(\d{4})[-./](\d{1,2})[-./](\d{1,2})(?!\d)"), "ymd"),
    (re.compile(r"(?<![\d.])(\d{1,2})\s?[-./]\s?(\d{1,2})\s?[-./]\s?(\d{4})(?!\d)"), "dmy"),
    (re.compile(rf"(?<!\d)(\d{{1,2}})(?:st|nd|rd|th)?[. ]\s?{_MONTH}[.,]?\s?(\d{{4}})(?!\d)"), "dMy"),
    (re.compile(rf"\b{_MONTH}\.?\s?(\d{{1,2}})(?:st|nd|rd|th)?,?\s?(\d{{4}})(?!\d)"), "Mdy"),
)


def _find_date(folded: str, month_first: bool) -> date | None:
    best: tuple[int, date] | None = None
    for pattern, order in _DATE_RES:
        match = pattern.search(folded)
        if match is None:
            continue
        a, b, c = match.groups()
        if order == "ymd":
            year, month, day = int(a), int(b), int(c)
        elif order == "dMy":
            year, month, day = int(c), _MONTHS[b], int(a)
        elif order == "Mdy":
            year, month, day = int(c), _MONTHS[a], int(b)
        else:
            year, month, day = int(c), int(b), int(a)
            if month > 12 or (month_first and "/" in match.group(0) and day <= 12):
                month, day = day, month
        try:
            value = date(year, month, day)
        except ValueError:
            continue
        if best is None or match.start() < best[0]:
            best = (match.start(), value)
    return best[1] if best else None


def tax_id_is_valid(tax_id: str) -> bool:
    """The last digit of a Serbian PIB is an ISO 7064 MOD 11,10 check."""
    if not re.fullmatch(r"[0-9]{9}", tax_id):
        return False
    product = 10
    for digit in tax_id[:8]:
        total = (int(digit) + product) % 10 or 10
        product = total * 2 % 11
    return (11 - product) % 10 == int(tax_id[8])


def _iban_is_valid(iban: str) -> bool:
    if not re.fullmatch(r"[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}", iban):
        return False
    return int("".join(str(int(c, 36)) for c in iban[4:] + iban[:4])) % 97 == 1


# --- Finding a value from its label -----------------------------------------------------------------------------------


def _beside(line: PlacedLine, lines: list[PlacedLine]) -> list[PlacedLine]:
    """What stands to the right in the same row, nearest first."""
    row = [
        other
        for other in lines
        if other is not line
        and other.page == line.page
        and other.x1 >= line.x2 - 0.01
        and abs(other.middle - line.middle) < 0.6 * max(line.height, other.height)
    ]
    return sorted(row, key=lambda other: other.x1)


def _below(line: PlacedLine, lines: list[PlacedLine], reach: float = 1.5) -> PlacedLine | None:
    """The nearest line under this one in the same column, if it is within reach, measured in line heights."""
    column = [
        other
        for other in lines
        if other.page == line.page
        and other.middle > line.middle
        and other.y1 >= line.middle
        and other.y1 - line.y2 < reach * line.height
        and min(other.x2, line.x2) > max(other.x1, line.x1)
    ]
    return min(column, key=lambda other: (other.y1, other.x1), default=None)


def _labelled[T](
    lines: list[PlacedLine],
    labels: Sequence[str],
    read: Callable[[str], T | None],
    read_alone: Callable[[str], T | None] | None = None,
    read_row: Callable[[str], T | None] | None = None,
) -> T | None:
    """
    The value of the first label, in order of preference, that has one: behind it in the line, to its right, or below.
    Below, the value must fill its line, because a full row there belongs to several columns.
    """
    for label in labels:
        pattern = re.compile(label)
        for line in lines:
            folded, positions = line.folded
            for match in pattern.finditer(folded):
                rest = line.text[positions[match.end()] :]
                value = read(rest)
                if value is None and not re.search(r"\w", fold_text(rest)):
                    beside = " ".join(other.text for other in _beside(line, lines))
                    value = (read_row or read)(beside) if beside else None
                    below = _below(line, lines) if value is None else None
                    under_it = _below(below, lines, reach=4) if below is not None else None
                    # With one more value under it, this is a column of items and not the answer.
                    if below is not None and (under_it is None or (read_alone or read)(under_it.text) is None):
                        value = (read_alone or read)(below.text)
                if value is not None:
                    return value
    return None


# --- Labels, already folded -------------------------------------------------------------------------------------------

_NUMBER_LABELS = (
    r"\b(?:broj|br\.?)\s+(?:fakture|racuna|predracuna|dokumenta)\s*[:.]*",
    r"^\W*(?:avansni |konacni )?(?:faktura|predracun|racun|knjizno odobrenje)(?:\s*[-/]?\s*(?:otpremnica|racun))?"
    r"\s*(?:broj|br)\b\s*[:.]*",
    r"\b(?:tax |proforma |commercial )?invoice\s*(?:number|num|no|nr|id|#)\s*[:.#]*",
    r"\b(?:rechnungsnummer|rechnung nr|factura n[ou]?)\b\s*[:.]*",
    r"^\W*(?:faktura|predracun|racun|invoice)\s*[:#]*(?=\s*\S*\d)",
)
_ISSUED_LABELS = (
    r"\bdatum (?:izdavanja|fakture|racuna|fakturisanja)(?: racuna| fakture)?\s*[:.]*",
    r"\bmesto i datum izdavanja(?: racuna)?\s*[:.]*",
    r"\b(?:invoice date|date of issue|issue date|date issued|rechnungsdatum)\s*[:.]*",
    r"\bpfr vreme\s*[:.]*",
    r"\bdatum\s*[:.]*(?=\s*\d|\s*$)",
    r"(?<!due )(?<!delivery )(?<!expiry )\bdate\s*[:.]*(?=\s*\w{0,9}\s?\d|\s*$)",
)
_DUE_LABELS = (
    r"\brok (?:za )?placanj[ae]\s*[:.]*",
    r"\bdatum (?:dospeca|dospijeca|valute|placanja)\s*[:.]*",
    r"\bvaluta(?: placanja)?\s*[:.]*",
    r"\b(?:payment )?due(?: date)?\s*[:.]*",
    r"\bdatum prispeca\s*[:.]*",
)
# "Uplatite na račun ... u roku od 10 (deset) dana", but not the time allowed for complaints.
_TERM = re.compile(
    r"(?:\brok (?:za )?placanj[ae]|\buplat(?:u|iti|ite|a)\b[^.!?]{0,90}\brok(?:u|a)?|\bpayment (?:within|terms))"
    r"[\s:]*(?:od|net)?\s*(\d{1,3})\s*(?:\([^)]{1,20}\)\s*)?(?:dan|day)"
)
_CURRENCY_NOTE = r"(?:\s*\(?\s*(?:u\s+)?(?:rsd|din\.?|dinara|eur|usd|gbp)\s*\)?)?\s*[:.=]*"
_TOTAL_LABELS = tuple(
    label + _CURRENCY_NOTE
    for label in (
        r"\b(?:ukupno|iznos|svega|ukupan iznos) (?:za (?:placanje|uplatu|naplatu))",
        r"\bza (?:placanje|uplatu|naplatu)",
        r"\b(?:total due|amount due|balance due|grand total|total amount|invoice total)",
        r"\bukupn[oa] (?:sa|s) pdv(?:-om)?",
        r"\bukupan iznos(?! poreza| pdv)",
        r"^\W*(?:ukupno|svega)(?! pdv| osnovica| bez)",
        r"^\W*total(?! tax| vat| net)",
    )
)
_NET_LABELS = tuple(
    label + _CURRENCY_NOTE
    for label in (
        r"\b(?:ukupna |poreska )?osnovica(?: za pdv)?",
        r"\b(?:ukupno|iznos|vrednost) bez pdv(?:-a)?",
        r"\b(?:sub ?total|net amount|total net|taxable amount)",
    )
)
_VAT_LABELS = tuple(
    label + _CURRENCY_NOTE
    for label in (
        r"\bukupan iznos poreza",
        r"\b(?:ukupno|ukupan|iznos|obracunat[io]?) pdv(?:-a)?",
        r"(?<!stopa )(?<!sa )(?<!bez )(?<!osnovica za )\bpdv(?!-)\s*(?:\(?\s*\d{1,2}(?:[.,]\d+)?\s?%\s*\)?)?",
        r"\b(?:vat|sales tax|tax)(?: amount)?\s*(?:\(?\s*\d{1,2}(?:[.,]\d+)?\s?%\s*\)?)?",
    )
)
_NOT_IN_VAT = re.compile(r"\bnije (?:u sistemu|obveznik|u) pdv|not in (?:the )?(?:vat|pdv) system")

_ISSUER_HEADING = re.compile(
    r"^\W*(?:prodavac|izdavalac(?: racuna| fakture)?|pruzalac usluga?e?|isporucilac|dobavljac|izvodjac|seller|vendor"
    r"|supplier|service provider|bill from|from)\b\s*(?:/\s*\w+\s*)?[:.]*"
)
_BUYER_HEADING = re.compile(
    r"^\W*(?:kupac|klijent|narucilac|primalac (?:racuna|usluga?e?)|investitor|buyer|customer|client|bill(?:ed)? to"
    r"|sold to|invoice to)\b\s*(?:/\s*\w+\s*)?[:.]*"
)
_NOT_A_NAME = re.compile(
    r"^\W*(?:pib|mb|mbr|maticni|adresa|address|tel|telefon|phone|fax|e-?mail|www|http|racun|tekuci|datum|date|jbkjs"
    r"|iban|swift|vat|tax|name|naziv|ime|faktura|invoice)\b"
)
_COMPANY = re.compile(r"\b(?:d\.?\s?o\.?\s?o|a\.\s?d|preduzetnik|pr|jkp|jp|llc|ltd|gmbh|inc|szr|str)\b\.?")
_TAX_ID_LABEL = r"\b(?:pib|poreski (?:identifikacioni )?broj|tax id)\b[^\d]{0,12}"


def _read_number(text: str) -> str | None:
    match = re.match(r"[\s:.#]*((?:[^\W\d_]{1,6}[-/ ]?)?\d[\w/.-]*)", text)
    if match is None:
        return None
    number = match.group(1).rstrip(".-/")
    is_date = _find_date(fold_text(number), False) is not None
    is_account = re.fullmatch(r"\d{3}-\d{1,13}-\d{2}", number) is not None
    return None if is_date or is_account else number


def _read_name(text: str) -> str | None:
    name = text.strip(" \t:;,-|=_").lstrip(". ")
    letters = sum(c.isalpha() for c in name)
    if letters < 3 or letters < 0.5 * len(name.replace(" ", "")) or _NOT_A_NAME.match(fold_text(name)):
        return None
    return name


@dataclass
class _Party:
    name: str | None = None
    tax_id: str | None = None


def _party(lines: list[PlacedLine], heading: re.Pattern[str], other_heading: re.Pattern[str]) -> _Party:
    """The name and tax ID under (or behind) a heading such as "Kupac", without straying into the next column."""
    for line in lines:
        folded, positions = line.folded
        match = heading.match(folded)
        if match is None:
            continue
        rest = line.text[positions[match.end()] :]
        if other_heading.match(fold_text(rest)):
            continue  # "Prodavac  Kupac" read as one line: its columns cannot be told apart.

        right_edge = min((o.x1 for o in _beside(line, lines) if o.x1 > line.x1 + 0.15), default=1.01) - 0.01
        block: list[PlacedLine] = []
        bottom = line
        for other in sorted(lines, key=lambda o: o.y1):
            if other.page != line.page or other.y1 < line.middle or other is line:
                continue
            if not (line.x1 - 0.03 <= other.x1 < right_edge):
                continue
            if other.y1 - bottom.y2 > 2.5 * line.height or other_heading.match(other.folded[0]) or len(block) >= 9:
                break
            block.append(other)
            bottom = other

        if ":" not in rest and rest.strip() and _read_name(rest) is None:
            continue
        name = _read_name(rest) or next((n for n in (_read_name(o.text) for o in block[:3]) if n), None)
        tax_id = _labelled([line, *block], (_TAX_ID_LABEL,), _read_tax_id)
        if name or tax_id:
            return _Party(name, tax_id)
    return _Party()


def _read_tax_id(text: str) -> str | None:
    match = re.match(r"\D{0,6}(\d{9})(?!\d)", text)
    return match.group(1) if match and tax_id_is_valid(match.group(1)) else None


def _find_account(lines: list[PlacedLine]) -> str | None:
    for line in lines:
        for match in re.finditer(r"(?<![\d-])(\d{3})-?(\d{1,13})-?(\d{2})(?![\d-])", line.text):
            if "-" not in match.group(0) and len(match.group(0)) != 18:
                continue
            account = match.group(1) + match.group(2).zfill(13) + match.group(3)
            if account_is_valid(account):
                return format_account(account)
        for match in re.finditer(r"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]){11,30}\b", line.text):
            iban = match.group(0).replace(" ", "")
            if _iban_is_valid(iban):
                return iban
    return None


def _consistent_amounts(
    total: Decimal | None, net: Decimal | None, vat: Decimal | None, seen: set[Decimal]
) -> tuple[Decimal | None, Decimal | None, Decimal | None]:
    """Net and VAT must add up to the total; otherwise look for two amounts on the page that do."""
    cent = Decimal("0.02")
    if total is None:
        return (net + vat if net is not None and vat is not None else None), net, vat
    if net is not None and vat is not None and abs(net + vat - total) <= cent:
        return total, net, vat
    for a, b in combinations(sorted(seen, reverse=True), 2):
        if b > 0 and abs(a + b - total) <= cent and any(abs(a * rate - b) <= cent for rate in _VAT_RATES):
            return total, a, b
    if vat is not None and net is None and 0 <= vat < total / 2:
        return total, total - vat, vat
    if net is not None and vat is None and total / 2 < net <= total:
        return total, net, total - net
    return total, None, None


_VAT_RATES = (Decimal("0.20"), Decimal("0.10"), Decimal("0.08"), Decimal("0.19"), Decimal("0.21"), Decimal("0.25"))


def extract_invoice(lines: list[PlacedLine], codes: Sequence[CodeDto] = ()) -> dict[str, str | None]:
    """
    Dates come out as 2026-02-03 and amounts as 120000.00, so that they can be sorted and added up. A fiscal or payment
    QR code says exactly what the paper says, so its amount and account win over recognized text.
    """
    folded_text = "\n".join(line.folded[0] for line in lines)
    receipt = next((c for c in codes if c.kind == "fiscal_receipt" and c.fields), None)
    payment = next((c for c in codes if c.kind == "payment"), None)

    def read_amount(text: str) -> Decimal | None:
        return next(iter(_amounts(text)), None)

    def read_last_amount(text: str) -> Decimal | None:
        return next(iter(reversed(_amounts(text))), None)

    def read_only_amount(text: str) -> Decimal | None:
        rest = re.sub(r"rsd|din\.?|eur|usd|gbp|[€$£=:\s]", "", _AMOUNT_RE.sub("", fold_text(text), count=1))
        return read_amount(text) if not rest else None

    currency = next((c.fields["currency"] for c in (receipt, payment) if c and "currency" in c.fields), None)
    if currency is None:
        counts = {code: len(pattern.findall(folded_text)) for code, pattern in _CURRENCIES}
        most_common = max(counts, key=lambda code: counts[code])
        if counts[most_common]:
            currency = most_common
        elif re.search(r"\b(?:pdv|pib|racun|faktura)\b", folded_text):
            currency = "RSD"

    def read_date(text: str) -> date | None:
        return _find_date(fold_text(text), month_first=currency == "USD")

    issued = _labelled(lines, _ISSUED_LABELS, read_date)
    due = _labelled(lines, _DUE_LABELS, read_date)
    if due is None and issued is not None:
        term = _TERM.search(folded_text)
        due = issued + timedelta(days=int(term.group(1))) if term else None
    number = _labelled(lines, _NUMBER_LABELS, _read_number)

    total = _labelled(lines, _TOTAL_LABELS, read_last_amount, read_only_amount)
    net = _labelled(lines, _NET_LABELS, read_amount, read_only_amount)
    vat = _labelled(lines, _VAT_LABELS, read_amount, read_only_amount)
    for code in (payment, receipt):
        if code and "amount" in code.fields:
            total = Decimal(code.fields["amount"])
    if _NOT_IN_VAT.search(folded_text) and total is not None:
        net, vat = total, Decimal("0.00")
    else:
        total, net, vat = _consistent_amounts(total, net, vat, {a for line in lines for a in _amounts(line.text)})

    issuer = _party(lines, _ISSUER_HEADING, _BUYER_HEADING)
    buyer = _party(lines, _BUYER_HEADING, _ISSUER_HEADING)
    tax_ids = [
        match.group(1)
        for line in lines
        for match in re.finditer(_TAX_ID_LABEL + r"(\d{9})(?!\d)", line.folded[0])
        if tax_id_is_valid(match.group(1))
    ]
    beside = _labelled(lines, (_TAX_ID_LABEL,), _read_tax_id)
    tax_ids = list(dict.fromkeys(tax_ids + ([beside] if beside else [])))

    if receipt or "fiskalni racun" in folded_text:
        # A receipt starts with the seller's tax ID and, under it, the name of the shop.
        for index, line in enumerate(lines[:12]):
            match = re.fullmatch(r"\D{0,6}(\d{9})", line.text.strip())
            if match and tax_id_is_valid(match.group(1)):
                issuer.tax_id = issuer.tax_id or match.group(1)
                if index + 1 < len(lines):
                    issuer.name = issuer.name or _read_name(lines[index + 1].text)
                break

    unclaimed = [t for t in tax_ids if t not in (issuer.tax_id, buyer.tax_id)]
    if issuer.tax_id is None and unclaimed:
        issuer.tax_id = unclaimed.pop(0)
    if buyer.tax_id is None and unclaimed:
        buyer.tax_id = unclaimed.pop(0)

    if payment:
        issuer.name = issuer.name or payment.fields.get("payee", "").split(", ")[0] or None
        buyer.name = buyer.name or payment.fields.get("payer", "").split(", ")[0] or None
    if issuer.name is None:
        issuer.name = next(
            (
                _read_name(line.text)
                for line in lines
                if line.page == 1 and _COMPANY.search(line.folded[0]) and line.text.strip() != buyer.name
                and len(line.text) <= 80 and _read_name(line.text)
            ),
            None,
        )

    if receipt:
        number = receipt.fields["receipt_number"]
        printed = issued
        issued = date.fromisoformat(receipt.fields["issued_at"][:10])
        # The code has UTC time; just after midnight the paper already shows the next day.
        if printed is not None and abs((printed - issued).days) == 1:
            issued = printed

    def plain(amount: Decimal | None) -> str | None:
        return None if amount is None else f"{amount:.2f}"

    return {
        "issuer_name": issuer.name,
        "issuer_tax_id": issuer.tax_id,
        "buyer_name": buyer.name,
        "buyer_tax_id": buyer.tax_id,
        "invoice_number": number,
        "issue_date": issued.isoformat() if issued else None,
        "due_date": due.isoformat() if due else None,
        "net_amount": plain(net),
        "vat_amount": plain(vat),
        "total_amount": plain(total),
        "currency": currency,
        "account": (payment and payment.fields.get("account")) or _find_account(lines),
    }
