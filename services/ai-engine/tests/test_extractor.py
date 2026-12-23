from app.extraction.extractor import extract_fields


def test_extract_id_card_english_and_serbian_fields():
    lines = [
        "REPUBLIC OF SERBIA - IDENTITY CARD",
        "Surname: PETROVIC",
        "Given Name: MARKO",
        "Date of Birth: 15.08.1991",
        "Expiry Date: 15.08.2031",
        "ID No: SRB-9845123",
    ]
    full_text = "\n".join(lines)
    fields = extract_fields("IdCard", full_text, lines)

    assert fields["document_type"] == "Identification Document"
    assert fields["full_name"] is not None
    assert "PETROVIC" in fields["full_name"] or "MARKO" in fields["full_name"]
    assert fields["document_number"] == "SRB-9845123"
    assert fields["date_of_birth"] == "15.08.1991"
    assert fields["expiry_date"] == "15.08.2031"
    assert "15.08.1991" in fields["dates_found"]
    assert "15.08.2031" in fields["dates_found"]

    serbian_lines = [
        "LIČNA KARTA",
        "Ime: Jelena",
        "Prezime: Jovanović",
        "Datum rođenja: 03/11/1988",
        "Br: 012345678",
    ]
    sr_fields = extract_fields("IdCard", "\n".join(serbian_lines), serbian_lines)
    assert sr_fields["document_type"] == "Identification Document"
    assert sr_fields["full_name"] is not None
    assert "Jelena" in sr_fields["full_name"]
    assert sr_fields["document_number"] == "012345678"
    assert sr_fields["date_of_birth"] == "03/11/1988"


def test_extract_form_key_value_pairs_and_entities():
    lines = [
        "Employee Expense Reimbursement Form",
        "Employee Name: Alice Johnson",
        "Department - Engineering",
        "Submission Date: 2026-03-14",
        "Contact Email: alice.johnson@company.org",
        "Phone: +1-555-234-5678",
        "Total Requested: $1,234.56",
        "Bonus Allowance: €50",
        "Local Fee: 1.200,00 RSD",
    ]
    full_text = "\n".join(lines)
    fields = extract_fields("Form", full_text, lines)

    assert fields["form_title"] == "Employee Expense Reimbursement Form"
    kv = fields["key_value_pairs"]
    assert {"key": "Employee Name", "value": "Alice Johnson"} in kv
    assert {"key": "Department", "value": "Engineering"} in kv
    assert "2026-03-14" in fields["dates"]
    assert "alice.johnson@company.org" in fields["emails"]
    assert any("555-234-5678" in p for p in fields["phone_numbers"])
    assert any("$1,234.56" in m for m in fields["monetary_amounts"])
    assert any("€50" in m for m in fields["monetary_amounts"])
    assert any("1.200,00 RSD" in m for m in fields["monetary_amounts"])


def test_extract_document_and_unknown_metadata():
    lines = [
        "Quarterly Architecture Review",
        "Published on March 10, 2026 by architecture team.",
        "Contact architecture@example.com or visit https://docs.example.com/arch for details.",
        "Budget approved: USD 25000 for infrastructure scaling infrastructure reliability.",
    ]
    full_text = "\n".join(lines)
    for cat in ("Document", "Unknown"):
        fields = extract_fields(cat, full_text, lines)
        assert fields["title_guess"] == "Quarterly Architecture Review"
        assert fields["word_count"] > 15
        assert fields["line_count"] == 4
        assert fields["estimated_reading_time_sec"] >= 1
        assert "architecture@example.com" in fields["emails"]
        assert "https://docs.example.com/arch" in fields["urls"]
        assert "March 10, 2026" in fields["dates"]
        assert any("USD 25000" in m for m in fields["monetary_amounts"])
        assert len(fields["top_keywords"]) <= 6
        assert "architecture" in fields["top_keywords"]


def test_extract_id_card_when_ocr_drops_spaces_after_labels():
    # Actual RapidOCR output for sample-documents/id-driver-license.png (relevant lines).
    lines = [
        "NEW YORK STATE",
        "DRIVERLICENSE",
        "ID123456789",
        "2345ANYWHERESTREET",
        "YOURCITY,NY12345",
        "DOB08/31/1978",
        "Expires08/31/2021",
        "lssued08/31/2013",
        "ABC3456789",
    ]
    fields = extract_fields("IdCard", "\n".join(lines), lines)

    assert fields["document_number"] == "123456789"
    assert fields["date_of_birth"] == "08/31/1978"
    assert fields["expiry_date"] == "08/31/2021"
    assert fields["dates_found"] == ["08/31/1978", "08/31/2021", "08/31/2013"]
    # The card has no name label, so no name is guessed.
    assert fields["full_name"] is None


def test_extract_id_card_labels_without_separator_use_label_not_position():
    lines = ["Issued 08/31/2013", "Expires 08/31/2021", "DOB 08/31/1978", "ID 123 456 789"]
    fields = extract_fields("IdCard", "\n".join(lines), lines)

    assert fields["date_of_birth"] == "08/31/1978"
    assert fields["expiry_date"] == "08/31/2021"
    assert fields["document_number"] == "123 456 789"


def test_extract_id_card_never_reports_a_label_or_date_as_document_number():
    lines = ["DOB08/31/1978", "Expires08/31/2021", "No 12-12-2020"]
    assert extract_fields("IdCard", "\n".join(lines), lines)["document_number"] is None


def test_extract_id_card_skips_short_stamps_when_number_label_is_misread():
    lines = ["D 123 456 789", "AUG-78", "ABC3456789"]
    assert extract_fields("IdCard", "\n".join(lines), lines)["document_number"] == "ABC3456789"


def test_dates_are_not_matched_inside_longer_digit_runs():
    text = "Ref 9912/12/20201 Published March10,2026"
    assert extract_fields("Document", text, [text])["dates"] == ["March10,2026"]
