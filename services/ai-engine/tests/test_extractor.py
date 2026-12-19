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
