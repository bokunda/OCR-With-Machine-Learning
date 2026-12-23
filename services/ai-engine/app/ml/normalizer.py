import re
import unicodedata

KEEP_SHORT_TOKENS: frozenset[str] = frozenset({"id", "no", "cv", "br"})

STOPWORDS: frozenset[str] = frozenset(
    {
        # English
        "a", "an", "and", "any", "are", "at", "be", "been", "being", "both",
        "but", "by", "can", "could", "did", "do", "does", "doing", "during",
        "each", "for", "from", "had", "has", "have", "her", "him", "his", "in",
        "into", "is", "it", "its", "just", "know", "like", "make", "may",
        "more", "must", "not", "now", "of", "on", "one", "only", "or", "other",
        "our", "out", "over", "should", "she", "some", "such", "take", "than",
        "that", "the", "their", "them", "then", "there", "these", "they",
        "this", "those", "through", "time", "to", "under", "very", "was",
        "were", "what", "when", "where", "which", "while", "who", "will",
        "with", "would", "year", "you", "your", "about", "after", "all",
        "also", "because", "before", "between",
        # French
        "au", "aux", "avec", "ce", "ces", "cet", "cette", "chez", "comme",
        "dans", "de", "des", "donc", "dont", "du", "elle", "elles", "en",
        "entre", "est", "et", "être", "avoir", "faire", "fait", "il", "ils",
        "la", "le", "les", "mais", "nous", "ou", "par", "pas", "plus", "pour",
        "que", "qui", "quoi", "sans", "se", "sont", "sous", "sur", "tout",
        "tous", "toute", "toutes", "un", "une", "vers", "vous", "aussi",
        "autre", "autres",
        # Serbian (Latin & Cyrillic, clean UTF-8)
        "i", "u", "na", "za", "od", "do", "se", "je", "su", "sa", "o", "po",
        "iz", "ka", "da", "ne", "ili", "ali", "ako", "kao", "što", "sto",
        "koji", "koja", "koje", "kojeg", "kojem", "kojim", "ovo", "ova", "taj",
        "ta", "to", "tako", "tada", "sada", "ovde", "tamo", "gde", "kada",
        "kako", "zašto", "zasto", "zato", "jer", "dok", "pre", "posle",
        "nakon", "kod", "bez", "zbog", "radi", "kroz", "među", "medju",
        "između", "izmedju", "prema", "protiv", "osim", "samo", "već", "vec",
        "još", "jos", "sve", "svi", "sva", "svaki", "svaka", "svako", "neki",
        "neka", "neko", "nema", "ima", "biti", "jeste", "jesu", "nije", "nisu",
        "bilo", "bila", "bio", "bili", "može", "moze", "mogu",
        "и", "у", "на", "за", "од", "до", "се", "је", "су", "са", "о", "по",
        "из", "ка", "да", "не", "или", "али", "ако", "као", "што", "који",
        "која", "које", "ово", "ова", "тај", "та", "то", "тако", "сада",
        "овде", "где", "када", "како", "зато", "јер", "док", "пре", "после",
        "након", "код", "без", "због", "ради", "кроз", "међу", "између",
        "према", "против", "само", "већ", "још", "све", "сви", "сва", "сваки",
        "свака", "неки", "нека", "неко", "нема", "има", "бити", "јесте",
        "није", "нису", "било", "била", "био", "били", "може", "могу",
    }
)

_HTML_TAG_RE = re.compile(r"<[^<>]+>")
_URL_RE = re.compile(r"(?:https?://|www\.)[^\s]+")
_EMAIL_RE = re.compile(r"[^\s@]+@[^\s@]+\.[^\s@]+")
_DOLLAR_RE = re.compile(r"\$+")
_EURO_RE = re.compile(r"€+")
_NUMBER_RE = re.compile(r"\d+")
_NON_WORD_RE = re.compile(r"[^\w\s]|_")


def normalize_text(raw_text: str) -> str:
    """Normalize OCR text into clean, deduplication-ready tokens."""
    if not raw_text or not raw_text.strip():
        return ""

    text = unicodedata.normalize("NFKC", raw_text).lower()
    text = _HTML_TAG_RE.sub(" ", text)
    text = _URL_RE.sub(" httpaddr ", text)
    text = _EMAIL_RE.sub(" emailaddr ", text)
    text = _DOLLAR_RE.sub(" dollar ", text)
    text = _EURO_RE.sub(" euro ", text)
    text = _NUMBER_RE.sub(" number ", text)
    text = _NON_WORD_RE.sub(" ", text)

    tokens = [
        tok
        for tok in text.split()
        if (len(tok) >= 3 or tok in KEEP_SHORT_TOKENS) and tok not in STOPWORDS
    ]
    return " ".join(tokens)
