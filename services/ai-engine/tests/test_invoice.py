from decimal import Decimal

import pytest

from app.extraction.extractor import extract_fields
from app.extraction.invoice import PlacedLine, extract_invoice, lines_without_places, parse_amount, tax_id_is_valid
from app.schemas import BoundingBox, CodeDto

SELLER_TAX_ID = "123456788"
BUYER_TAX_ID = "987654328"
ACCOUNT = "160-123456-54"


def _page(*rows: tuple[float, list[tuple[float, str]]]) -> list[PlacedLine]:
    """Rows of (top, [(left, text), ...]); a character is 0.9% of the page wide."""
    return [
        PlacedLine(text, 1, left, top, left + 0.009 * len(text), top + 0.012) for top, row in rows for left, text in row
    ]


def _code(kind: str, fields: dict[str, str]) -> CodeDto:
    return CodeDto(format="QR Code", text="x", kind=kind, fields=fields, bbox=BoundingBox(x1=0, y1=0, x2=1, y2=1))


INVOICE = _page(
    (0.05, [(0.1, "Faktura br. 45/2026")]),
    (0.08, [(0.1, "Datum izdavanja:"), (0.4, "Rok za plaćanje:")]),
    (0.095, [(0.1, "03.02.2026."), (0.4, "05.03.2026.")]),
    (0.15, [(0.1, "Prodavac"), (0.55, "Kupac")]),
    (0.17, [(0.1, "Drvomont Primer d.o.o."), (0.55, "Kafe Uzorak PR")]),
    (0.19, [(0.1, "Testna 1, Novi Sad"), (0.55, f"PIB: {BUYER_TAX_ID}")]),
    (0.21, [(0.1, f"PIB: {SELLER_TAX_ID}"), (0.55, "Primerna 2, Niš")]),
    (0.40, [(0.1, "Osnovica"), (0.3, "PDV 20%"), (0.5, "Ukupno")]),
    (0.415, [(0.1, "50.000,00"), (0.3, "10.000,00"), (0.5, "60.000,00")]),
    (0.45, [(0.3, "Ukupno za uplatu (RSD):"), (0.6, "60.000,00")]),
    (0.50, [(0.1, f"Tekući račun: {ACCOUNT}")]),
)
FIELDS = {
    "issuer_name": "Drvomont Primer d.o.o.",
    "issuer_tax_id": SELLER_TAX_ID,
    "buyer_name": "Kafe Uzorak PR",
    "buyer_tax_id": BUYER_TAX_ID,
    "invoice_number": "45/2026",
    "issue_date": "2026-02-03",
    "due_date": "2026-03-05",
    "net_amount": "50000.00",
    "vat_amount": "10000.00",
    "total_amount": "60000.00",
    "currency": "RSD",
    "account": ACCOUNT,
}


def test_tax_id_check_digit():
    assert tax_id_is_valid(SELLER_TAX_ID) and tax_id_is_valid(BUYER_TAX_ID)
    assert not tax_id_is_valid("123456787")
    assert not tax_id_is_valid("12345678")


@pytest.mark.parametrize(
    ("text", "amount"),
    [("4.321,00", "4321"), ("120 000,00", "120000"), ("1,234.50", "1234.5"), ("12,30", "12.3"), ("12.000", "12000")],
)
def test_amounts_in_every_notation(text: str, amount: str):
    assert parse_amount(text) == Decimal(amount)


def test_values_beside_and_below_their_labels_in_two_columns():
    assert extract_invoice(INVOICE) == FIELDS


def test_cyrillic_invoice():
    lines = _page(
        (0.05, [(0.1, "Рачун број: 7-2026")]),
        (0.08, [(0.1, "Датум издавања: 3. фебруар 2026.")]),
        (0.15, [(0.1, "Продавац: Градња Пример доо"), (0.55, "Купац: Школа Узорак")]),
        (0.17, [(0.1, f"ПИБ: {SELLER_TAX_ID}"), (0.55, f"ПИБ: {BUYER_TAX_ID}")]),
        (0.40, [(0.1, "Укупно за плаћање"), (0.5, "1.200,00 динара")]),
    )
    fields = extract_invoice(lines)
    assert (fields["issuer_name"], fields["buyer_name"]) == ("Градња Пример доо", "Школа Узорак")
    assert (fields["issuer_tax_id"], fields["buyer_tax_id"]) == (SELLER_TAX_ID, BUYER_TAX_ID)
    assert (fields["invoice_number"], fields["issue_date"]) == ("7-2026", "2026-02-03")
    assert (fields["total_amount"], fields["currency"]) == ("1200.00", "RSD")


def test_english_invoice_with_american_dates():
    lines = lines_without_places(
        [
            "INVOICE # INV-1042",
            "Invoice Date: 03/25/2026",
            "Due Date: 04/08/2026",
            "Bill To: Jane Sample",
            "Subtotal: $1,000.00",
            "Tax (8%): $80.00",
            "Total Due: $1,080.00",
        ]
    )
    fields = extract_invoice(lines)
    assert (fields["invoice_number"], fields["buyer_name"]) == ("INV-1042", "Jane Sample")
    assert (fields["issue_date"], fields["due_date"]) == ("2026-03-25", "2026-04-08")
    assert [fields[k] for k in ("net_amount", "vat_amount", "total_amount")] == ["1000.00", "80.00", "1080.00"]
    assert fields["currency"] == "USD"


def test_codes_win_over_recognized_text():
    payment = _code("payment", {"amount": "61000.00", "currency": "RSD", "account": "325-1-23", "payee": "X d.o.o., Niš"})
    fields = extract_invoice(INVOICE, [payment])
    assert (fields["total_amount"], fields["account"]) == ("61000.00", "325-1-23")
    # Read from the paper, these no longer add up to the total, so they are left empty rather than wrong.
    assert (fields["net_amount"], fields["vat_amount"]) == (None, None)

    receipt = _code(
        "fiscal_receipt",
        {"amount": "120.00", "currency": "RSD", "issued_at": "2026-02-03T22:30:00Z", "receipt_number": "A-B-1"},
    )
    lines = lines_without_places(
        ["FISKALNI RAČUN", SELLER_TAX_ID, "Prodavnica 12", "Ukupan iznos poreza: 20,00", "PFR vreme: 04.02.2026 00:30:00"]
    )
    fields = extract_invoice(lines, [receipt])
    assert (fields["issuer_name"], fields["issuer_tax_id"]) == ("Prodavnica 12", SELLER_TAX_ID)
    assert (fields["invoice_number"], fields["issue_date"]) == ("A-B-1", "2026-02-04")
    assert [fields[k] for k in ("net_amount", "vat_amount", "total_amount")] == ["100.00", "20.00", "120.00"]


def test_payment_term_and_seller_outside_the_vat_system():
    lines = lines_without_places(
        [
            "Faktura 20260203/1",
            "Datum fakture: 3. 2. 2026",
            "Ukupno (RSD) 120 000,00",
            "Preduzetnik nije u sistemu PDV-a.",
            f"Molimo uplatite na račun {ACCOUNT} u roku od 10 (deset)",
            "dana od datuma fakture. Reklamacije u roku od 5 dana.",
        ]
    )
    fields = extract_invoice(lines)
    assert fields["due_date"] == "2026-02-13"
    assert [fields[k] for k in ("net_amount", "vat_amount", "total_amount")] == ["120000.00", "0.00", "120000.00"]


def test_doubtful_values_stay_empty():
    lines = lines_without_places(["Račun: 160-0000000123456-55", "PIB: 123456787", "Usluga 1 1 120 000,00", "Ukupno 1 20 000,00"])
    fields = extract_invoice(lines)
    for name in ("account", "issuer_tax_id", "total_amount", "invoice_number"):
        assert fields[name] is None, name
    assert set(extract_invoice([])) == set(FIELDS)


def test_extractor_uses_places_when_it_has_them():
    texts = [line.text for line in INVOICE]
    assert extract_fields("Invoice", "\n".join(texts), texts, INVOICE) == FIELDS
    assert extract_fields("Invoice", "\n".join(texts), texts)["invoice_number"] == "45/2026"
