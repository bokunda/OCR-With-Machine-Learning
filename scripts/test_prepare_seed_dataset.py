"""Verification suite for the curated seed dataset and sample documents."""

from __future__ import annotations

import csv
import unittest
from pathlib import Path

from prepare_seed_dataset import LABEL_TO_CATEGORY, clean_text, prepare_rows

SEED_CSV_PATH = Path("services/ai-engine/data/seed_dataset.csv")
SAMPLE_FILES = (
    Path("sample-documents/id-driver-license.png"),
    Path("sample-documents/form-application.jpg"),
    Path("sample-documents/doc-article.jpg"),
    Path("sample-documents/doc-serbian-enzynorm.png"),
)


class TestPrepareSeedDataset(unittest.TestCase):
    def test_clean_text_splits_fused_tokens_and_normalizes_whitespace(self) -> None:
        raw = "  Total   dollarnumber and euronumber foodollarnumber bareuronumber!  "
        cleaned = clean_text(raw)
        self.assertEqual(
            cleaned,
            "total dollar number and euro number foodollar number bareuro number!",
        )
        self.assertNotIn("dollarnumber", cleaned)
        self.assertNotIn("euronumber", cleaned)

    def test_prepare_rows_filters_short_and_deduplicates_majority_label(self) -> None:
        rows = [
            {"Text": "  ab ", "Type": "1"},
            {"Text": "", "Type": "2"},
            {"Text": "Hello   World", "Type": "2"},
            {"Text": "hello world", "Type": "2"},
            {"Text": "hello world", "Type": "3"},
        ]
        curated = prepare_rows(rows)
        self.assertEqual(curated, [("hello world", 2, "Document")])

    def test_seed_dataset_csv_exists_and_meets_invariants(self) -> None:
        self.assertTrue(SEED_CSV_PATH.is_file(), f"Missing {SEED_CSV_PATH}")

        with SEED_CSV_PATH.open("r", encoding="utf-8", newline="") as infile:
            reader = csv.reader(infile)
            header = next(reader)
            rows = list(reader)

        self.assertEqual(header, ["text", "label", "category"])
        self.assertGreaterEqual(len(rows), 430)
        self.assertLessEqual(len(rows), 460)

        seen_texts: set[str] = set()
        valid_categories = set(LABEL_TO_CATEGORY.values())

        for text, label_str, category in rows:
            self.assertGreaterEqual(len(text), 3)
            self.assertNotIn(text, seen_texts, f"Duplicate text found: {text[:40]!r}")
            seen_texts.add(text)
            self.assertNotIn("dollarnumber", text)
            self.assertNotIn("euronumber", text)
            self.assertIn(category, valid_categories)
            label = int(label_str)
            self.assertEqual(LABEL_TO_CATEGORY[label], category)

    def test_curated_sample_documents_exist_and_are_nonempty(self) -> None:
        for sample_path in SAMPLE_FILES:
            self.assertTrue(sample_path.is_file(), f"Missing {sample_path}")
            self.assertGreater(
                sample_path.stat().st_size, 0, f"Empty sample file: {sample_path}"
            )


if __name__ == "__main__":
    unittest.main(verbosity=2)
