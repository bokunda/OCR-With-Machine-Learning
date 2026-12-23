from app.ml.normalizer import normalize_text


def test_empty_and_whitespace_returns_empty():
    assert normalize_text("") == ""
    assert normalize_text("   \n\t\r  ") == ""


def test_unicode_nfkc_and_lowercasing():
    assert normalize_text("Ｈｅｌｌｏ ﬁle WORLD") == "hello file world"


def test_strips_html_tags():
    raw = "<div><h1>Invoice</h1><p>Total amount due</p></div>"
    assert normalize_text(raw) == "invoice total amount due"


def test_replaces_urls_and_emails_before_numbers():
    raw = "Visit https://example.com/item/123 or www.site45.org and email user99@test-domain.com"
    result = normalize_text(raw)
    assert "httpaddr" in result
    assert "emailaddr" in result
    assert "123" not in result
    assert "user99" not in result
    assert result == "visit httpaddr httpaddr email emailaddr"


def test_currency_and_numbers_never_fuse():
    assert normalize_text("Price is $100 and €50") == "price dollar number euro number"
    assert normalize_text("$$250 €€75") == "dollar number euro number"


def test_preserves_serbian_latin_cyrillic_and_french_accents():
    raw = "Lična karta Republika Srbija čćžšđ Лична карта документ café résumé"
    result = normalize_text(raw)
    for expected in ["lična", "karta", "republika", "srbija", "čćžšđ", "лична", "документ", "café", "résumé"]:
        assert expected in result.split()


def test_drops_short_tokens_except_whitelisted_and_filters_stopwords():
    raw = "The ID No CV Br is a an of at on le la les ko koji koja koje ovo taj document"
    result = normalize_text(raw)
    tokens = result.split()
    assert "id" in tokens
    assert "no" in tokens
    assert "cv" in tokens
    assert "br" in tokens
    assert "document" in tokens
    for stop in ["the", "is", "of", "les", "koji", "koja", "koje", "ovo", "taj"]:
        assert stop not in tokens


def test_underscores_and_punctuation_become_spaces():
    assert normalize_text("first_name: John-Doe, 2025!") == "first name john doe number"
