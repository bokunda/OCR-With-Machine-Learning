import base64
import hashlib
import struct
from urllib.parse import quote

import cv2
import numpy as np
import pytest
import zxingcpp

from app.schemas import BoundingBox
from app.vision.codes import account_is_valid, explain_code, format_account, outside_codes, read_codes, reference_is_valid

IPS = (
    "K:PR|V:01|C:1|R:160000000012345654|N:Vodovod Primer\r\nTestna 1\r\nBeograd|I:RSD1234,50"
    "|P:Ana Anić\r\nPrimerna 2|SF:189|S:Račun za jun|RO:97"
)


def _with_check(number: str) -> str:
    return f"{98 - int(number) * 100 % 97:02d}{number}"


def _receipt_link(amount: int = 12_345_000, tamper: bool = False) -> str:
    data = b"\x03" + b"ABCD1234" + b"EFGH5678" + struct.pack("<II", 200, 190) + struct.pack("<Q", amount)
    data += struct.pack(">Q", 1_700_000_000_000) + bytes([0, 1, 0]) + b"\x07" * 512
    digest = hashlib.md5(data).digest()
    if tamper:
        data = data[:25] + b"\x01" + data[26:]
    return "https://suf.purs.gov.rs/v/?vl=" + quote(base64.b64encode(data + digest).decode(), safe="")


def _page_with(text: str, fmt=zxingcpp.BarcodeFormat.QRCode, size: int = 420) -> np.ndarray:
    code = np.array(zxingcpp.write_barcode(fmt, text, width=size, height=size), dtype=np.uint8)
    page = np.full((1600, 1200, 3), 255, np.uint8)
    h, w = code.shape[:2]
    page[1000 : 1000 + h, 600 : 600 + w] = code[:, :, None] if code.ndim == 2 else code
    return page


def test_check_digits():
    assert account_is_valid("160000000012345654")
    assert not account_is_valid("160000000012345655")
    assert not account_is_valid("16000000001234565")
    assert format_account("160000000012345654") == "160-123456-54"
    assert reference_is_valid("97", _with_check("123456789"))
    assert not reference_is_valid("97", "00123456789")
    assert reference_is_valid("00", "anything")


def test_payment_code_on_a_page_is_read_and_explained():
    text = IPS + _with_check("20260601")
    [code] = read_codes(_page_with(text))
    assert (code.kind, code.problems) == ("payment", [])
    assert code.fields == {
        "account": "160-123456-54",
        "payee": "Vodovod Primer, Testna 1, Beograd",
        "amount": "1234.50",
        "currency": "RSD",
        "payer": "Ana Anić, Primerna 2",
        "payment_code": "189",
        "purpose": "Račun za jun",
        "reference": f"97 {_with_check('20260601')}",
    }
    assert 0.48 < code.bbox.x1 < 0.56 and 0.6 < code.bbox.y1 < 0.68
    assert code.bbox.x2 <= 1 and code.bbox.y2 <= 1


def test_wrong_check_digits_and_open_amounts_are_reported():
    meaning = explain_code("K:PR|V:01|C:1|R:160000000012345600|N:X|I:RSD0,00|SF:189|RO:97001234")
    assert meaning.problems == ["account", "reference"]
    assert "amount" not in meaning.fields


def test_fiscal_receipt_facts_come_from_the_link_itself():
    meaning = explain_code(_receipt_link())
    assert meaning.kind == "fiscal_receipt"
    assert meaning.fields == {
        "amount": "1234.50",
        "currency": "RSD",
        "issued_at": "2023-11-14T22:13:20Z",
        "receipt_number": "ABCD1234-EFGH5678-200",
        "counter": "190/200",
        "receipt_type": "normal",
        "transaction": "refund",
    }


@pytest.mark.parametrize(
    "link", [_receipt_link(tamper=True), "https://suf.purs.gov.rs/v/?vl=abc", "https://suf.purs.gov.rs/v/"]
)
def test_damaged_receipt_link_keeps_only_the_link(link: str):
    meaning = explain_code(link)
    assert (meaning.kind, meaning.fields) == ("fiscal_receipt", {})


@pytest.mark.parametrize(
    ("text", "kind"),
    [
        (_receipt_link().replace("suf.purs.gov.rs", "suf.purs.gov.rs.example.com"), "link"),
        (_receipt_link().replace("suf.purs.gov.rs", "suf.purs.gov.rs@example.com"), "link"),
        ("http://example.com", "link"),
        ("http://[", "text"),
        ("javascript:alert(1)", "text"),
        ("K:XX|R:1", "text"),
        ("5901234123457", "text"),
    ],
)
def test_other_codes(text: str, kind: str):
    assert explain_code(text).kind == kind


def test_small_and_rotated_codes_are_found_and_plain_pages_have_none():
    page = _page_with("http://example.com/abc")
    small = cv2.resize(page, None, fx=0.25, fy=0.25, interpolation=cv2.INTER_AREA)
    [code] = read_codes(small)
    assert code.text == "http://example.com/abc"
    assert 0.48 < code.bbox.x1 < 0.6
    assert len(read_codes(cv2.rotate(page, cv2.ROTATE_90_CLOCKWISE))) == 1

    text_page = np.full((1600, 1200, 3), 255, np.uint8)
    for row in range(20):
        cv2.putText(text_page, f"Line {row} |||| 1234567890 lIlIlI", (40, 60 + row * 70), 0, 1.4, (0, 0, 0), 3)
    assert read_codes(text_page) == []


def test_barcode_format_is_named():
    [code] = read_codes(_page_with("5901234123457", zxingcpp.BarcodeFormat.EAN13))
    assert (code.text, code.kind) == ("5901234123457", "text")
    assert "EAN" in code.format


def test_a_face_seen_in_a_code_is_left_out():
    codes = read_codes(_page_with(IPS))
    code = codes[0].bbox
    in_code = BoundingBox(x1=code.x1 + 0.05, y1=code.y1 - 0.01, x2=code.x2, y2=code.y2 - 0.03)
    portrait = BoundingBox(x1=0.1, y1=0.1, x2=0.3, y2=0.3)
    assert outside_codes([in_code, portrait], codes) == [portrait]
