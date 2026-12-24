"""QR codes and barcodes: finding them on a page and explaining the kinds that Serbian paperwork carries."""

import base64
import binascii
import hashlib
import re
import struct
from dataclasses import dataclass, field
from datetime import datetime, timezone
from decimal import Decimal
from urllib.parse import parse_qs, urlsplit

import cv2
import numpy as np
import zxingcpp

from app.schemas import BoundingBox, CodeDto
from app.vision.geometry import clamp01

MAX_CODES_PER_PAGE = 20
MAX_CODE_TEXT = 4000
_SMALL_IMAGE_SIDE = 2000

# Without ITF, Codabar and DataBar, which have weak checks and "find" codes in ordinary print.
_FORMATS = [
    zxingcpp.BarcodeFormat.QRCode,
    zxingcpp.BarcodeFormat.MicroQRCode,
    zxingcpp.BarcodeFormat.DataMatrix,
    zxingcpp.BarcodeFormat.Aztec,
    zxingcpp.BarcodeFormat.PDF417,
    zxingcpp.BarcodeFormat.Code128,
    zxingcpp.BarcodeFormat.Code39,
    zxingcpp.BarcodeFormat.EAN13,
    zxingcpp.BarcodeFormat.EAN8,
    zxingcpp.BarcodeFormat.UPCA,
    zxingcpp.BarcodeFormat.UPCE,
]


@dataclass
class CodeMeaning:
    kind: str = "text"
    fields: dict[str, str] = field(default_factory=dict)
    problems: list[str] = field(default_factory=list)


def account_is_valid(account: str) -> bool:
    """Serbian bank accounts end in an ISO 7064 MOD 97-10 check."""
    return bool(re.fullmatch(r"[0-9]{18}", account)) and 98 - int(account[:16]) * 100 % 97 == int(account[16:])


def format_account(account: str) -> str:
    """"160000000012345654" as people write it: bank, number, check digits."""
    if not re.fullmatch(r"[0-9]{18}", account):
        return account
    return f"{account[:3]}-{account[3:16].lstrip('0') or '0'}-{account[16:]}"


def reference_is_valid(model: str, reference: str) -> bool:
    """Only model 97 has a check: the first two digits are a MOD 97 check of the rest."""
    if model != "97":
        return True
    digits = re.sub(r"[\s-]", "", reference)
    return bool(re.fullmatch(r"[0-9]{3,}", digits)) and 98 - int(digits[2:]) * 100 % 97 == int(digits[:2])


def _parse_ips(text: str) -> CodeMeaning | None:
    """The National Bank's IPS QR: "K:PR|V:01|C:1|R:<account>|N:<payee>|I:RSD<amount>|...|RO:<model><reference>"."""
    parts = dict(part.split(":", 1) for part in text.strip().split("|") if ":" in part)
    if parts.get("K") not in {"PR", "PT", "PK"} or "R" not in parts:
        return None

    meaning = CodeMeaning(kind="payment")

    def put(name: str, value: str | None) -> None:
        cleaned = re.sub(r"\s+", " ", value or "").strip()
        if cleaned:
            meaning.fields[name] = cleaned

    account = parts["R"].strip()
    put("account", format_account(account))
    if not account_is_valid(account):
        meaning.problems.append("account")
    put("payee", re.sub(r"\s*[\r\n]+\s*", ", ", parts.get("N", "").strip()))
    amount = re.fullmatch(r"([A-Z]{3})([0-9]+(?:,[0-9]{0,2})?)", parts.get("I", "").strip())
    if amount:
        value = Decimal(amount.group(2).replace(",", ".").rstrip("."))
        # Bills without a fixed amount carry zero, which means "enter it yourself".
        if value > 0:
            put("amount", f"{value:.2f}")
            put("currency", amount.group(1))
    put("payer", re.sub(r"\s*[\r\n]+\s*", ", ", parts.get("P", "").strip()))
    put("payment_code", parts.get("SF"))
    put("purpose", parts.get("S"))
    reference = parts.get("RO", "").strip()
    if len(reference) > 2:
        model, number = reference[:2], reference[2:]
        put("reference", number if model == "00" else f"{model} {number}")
        if not reference_is_valid(model, number):
            meaning.problems.append("reference")
    return meaning


_RECEIPT_TYPES = {0: "normal", 1: "proforma", 2: "copy", 3: "training", 4: "advance"}
_RECEIPT_TRANSACTIONS = {0: "sale", 1: "refund"}


def _parse_fiscal_receipt(text: str) -> CodeMeaning | None:
    """
    The link on a Serbian fiscal receipt. Its "vl" holds the main facts in the layout of TaxCore's "Create Verification
    URL", closed with an MD5 of the rest. The link itself is never opened here.
    """
    url = urlsplit(text.strip())
    if url.scheme != "https" or url.netloc.lower() != "suf.purs.gov.rs":
        return None

    meaning = CodeMeaning(kind="fiscal_receipt")
    try:
        # "+" in the value arrives as a space.
        data = base64.b64decode(parse_qs(url.query)["vl"][0].replace(" ", "+"), validate=True)
    except (KeyError, binascii.Error, ValueError):
        return meaning
    if len(data) < 60 or hashlib.md5(data[:-16]).digest() != data[-16:]:
        return meaning

    try:
        requested_by, signed_by = data[1:9].decode("ascii"), data[9:17].decode("ascii")
        total_counter, type_counter = struct.unpack("<II", data[17:25])
        (amount,) = struct.unpack("<Q", data[25:33])
        (milliseconds,) = struct.unpack(">Q", data[33:41])
        issued_at = datetime.fromtimestamp(milliseconds / 1000, timezone.utc)
    except (UnicodeDecodeError, ValueError, OverflowError, OSError):
        return meaning

    meaning.fields = {
        "amount": f"{Decimal(amount) / 10000:.2f}",
        "currency": "RSD",
        "issued_at": issued_at.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "receipt_number": f"{requested_by}-{signed_by}-{total_counter}",
        "counter": f"{type_counter}/{total_counter}",
    }
    if data[41] in _RECEIPT_TYPES:
        meaning.fields["receipt_type"] = _RECEIPT_TYPES[data[41]]
    if data[42] in _RECEIPT_TRANSACTIONS:
        meaning.fields["transaction"] = _RECEIPT_TRANSACTIONS[data[42]]
    return meaning


def explain_code(text: str) -> CodeMeaning:
    try:
        meaning = _parse_ips(text) or _parse_fiscal_receipt(text)
        if meaning:
            return meaning
        if urlsplit(text.strip()).scheme in {"http", "https"}:
            return CodeMeaning(kind="link")
    except ValueError:  # An address urlsplit refuses, such as "http://[".
        pass
    return CodeMeaning()


def outside_codes(faces: list[BoundingBox], codes: list[CodeDto]) -> list[BoundingBox]:
    """Leaves out the "faces" that the detector sees in the pattern of a QR code."""

    def overlaps(face: BoundingBox, code: BoundingBox) -> bool:
        width = min(face.x2, code.x2) - max(face.x1, code.x1)
        height = min(face.y2, code.y2) - max(face.y1, code.y1)
        area = (face.x2 - face.x1) * (face.y2 - face.y1)
        return width > 0 and height > 0 and width * height > 0.3 * area

    return [face for face in faces if not any(overlaps(face, code.bbox) for code in codes)]


def read_codes(bgr_image: np.ndarray) -> list[CodeDto]:
    """Every readable code on the page, from top to bottom."""
    height, width = bgr_image.shape[:2]
    scale = 1.0
    found = zxingcpp.read_barcodes(bgr_image, formats=_FORMATS)
    if not found and max(height, width) < _SMALL_IMAGE_SIDE:
        scale = 2.0
        found = zxingcpp.read_barcodes(
            cv2.resize(bgr_image, None, fx=scale, fy=scale, interpolation=cv2.INTER_CUBIC), formats=_FORMATS
        )

    codes: list[CodeDto] = []
    for code in found:
        if not code.text.strip() or len(code.text) > MAX_CODE_TEXT:
            continue
        corners = [
            code.position.top_left,
            code.position.top_right,
            code.position.bottom_right,
            code.position.bottom_left,
        ]
        meaning = explain_code(code.text)
        codes.append(
            CodeDto(
                format=str(code.format),
                text=code.text,
                kind=meaning.kind,
                fields=meaning.fields,
                problems=meaning.problems,
                bbox=BoundingBox(
                    x1=clamp01(min(c.x for c in corners) / scale / width),
                    y1=clamp01(min(c.y for c in corners) / scale / height),
                    x2=clamp01(max(c.x for c in corners) / scale / width),
                    y2=clamp01(max(c.y for c in corners) / scale / height),
                ),
            )
        )
    codes.sort(key=lambda c: (round(c.bbox.y1, 2), c.bbox.x1))
    return codes[:MAX_CODES_PER_PAGE]
