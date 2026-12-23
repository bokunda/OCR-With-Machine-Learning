"""
Prepare a clean, deduplicated seed dataset from the legacy 2018 training CSV.

The committed seed_dataset.csv has since been edited by hand (invoices relabelled, Serbian examples added), so running
this again over it would lose that work.
"""

from __future__ import annotations

import argparse
import collections
import csv
import re
from pathlib import Path

LABEL_TO_CATEGORY: dict[int, str] = {
    1: "IdCard",
    2: "Document",
    3: "Form",
}

DEFAULT_INPUT = Path("OCRInovatec/Data/data_train.csv")
DEFAULT_OUTPUT = Path("services/ai-engine/data/seed_dataset.csv")


def clean_text(raw_text: str) -> str:
    """Normalize whitespace and split fused 2018 currency+number tokens."""
    text = raw_text.lower().strip()
    text = re.sub(r"\bdollarnumber\b", "dollar number", text)
    text = re.sub(r"\beuronumber\b", "euro number", text)
    text = re.sub(r"dollar(?=number)", "dollar ", text)
    text = re.sub(r"euro(?=number)", "euro ", text)
    text = re.sub(r"\s+", " ", text).strip()
    return text


def prepare_rows(rows: list[dict[str, str]]) -> list[tuple[str, int, str]]:
    """Clean, filter, and majority-deduplicate raw CSV rows."""
    label_votes: dict[str, collections.Counter[int]] = collections.defaultdict(
        collections.Counter
    )

    for row in rows:
        cleaned = clean_text(row.get("Text") or "")
        if len(cleaned) < 3:
            continue

        raw_type = (row.get("Type") or "").strip()
        if not raw_type:
            continue
        label = int(raw_type)
        if label not in LABEL_TO_CATEGORY:
            raise ValueError(f"Unsupported label {label!r} for text {cleaned[:40]!r}")

        label_votes[cleaned][label] += 1

    curated: list[tuple[str, int, str]] = []
    for text, counts in label_votes.items():
        # Deterministic tie-break on lowest label id if counts ever match.
        majority_label = min(
            counts.items(), key=lambda item: (-item[1], item[0])
        )[0]
        curated.append((text, majority_label, LABEL_TO_CATEGORY[majority_label]))

    return curated


def prepare_seed_dataset(input_path: Path, output_path: Path) -> int:
    """Read legacy training CSV and write curated UTF-8 seed dataset CSV."""
    with input_path.open("r", encoding="utf-8-sig", newline="") as infile:
        rows = list(csv.DictReader(infile))

    curated = prepare_rows(rows)

    output_path.parent.mkdir(parents=True, exist_ok=True)
    with output_path.open("w", encoding="utf-8", newline="") as outfile:
        writer = csv.writer(outfile)
        writer.writerow(["text", "label", "category"])
        writer.writerows(curated)

    return len(curated)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Curate and deduplicate the 2018 OCR training CSV into seed_dataset.csv."
    )
    parser.add_argument(
        "--input",
        type=Path,
        default=DEFAULT_INPUT,
        help="Path to raw legacy CSV (default: OCRInovatec/Data/data_train.csv)",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=DEFAULT_OUTPUT,
        help="Path to curated output CSV (default: services/ai-engine/data/seed_dataset.csv)",
    )
    return parser.parse_args()


def main() -> None:
    args = parse_args()
    count = prepare_seed_dataset(args.input, args.output)
    print(f"Wrote {count} deduplicated rows to {args.output}")


if __name__ == "__main__":
    main()
