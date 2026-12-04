#!/usr/bin/env python3
"""Compare shadow classifications with manual billing reviews.

CSV columns: operation_id,shadow_class,manual_class
Gate: 100% match on at least --min-ops operations (default 1000).
"""
from __future__ import annotations

import argparse
import csv
import sys
from pathlib import Path


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--min-ops", type=int, default=1000)
    args = parser.parse_args()

    rows: list[tuple[str, str, str]] = []
    with args.input.open(newline="", encoding="utf-8") as handle:
        reader = csv.DictReader(handle)
        required = {"operation_id", "shadow_class", "manual_class"}
        if not required.issubset(reader.fieldnames or []):
            print(f"missing columns: {sorted(required - set(reader.fieldnames or []))}", file=sys.stderr)
            return 2
        for row in reader:
            rows.append((row["operation_id"].strip(), row["shadow_class"].strip(), row["manual_class"].strip()))

    if len(rows) < args.min_ops:
        print(f"GATE=FAIL operation_count={len(rows)} required={args.min_ops}")
        return 1
    diffs = [(op, shadow, manual) for op, shadow, manual in rows if shadow != manual]
    matched = len(rows) - len(diffs)
    percent = (matched / len(rows)) * 100 if rows else 0.0
    lines = [
        "# Shadow Rollout Comparison",
        "",
        f"Operations: {len(rows)}",
        f"Matched: {matched}",
        f"Mismatched: {len(diffs)}",
        f"Match: {percent:.2f}%",
        f"Required: 100.00% on >= {args.min_ops}",
        "",
    ]
    if diffs:
        lines += ["## Differences", "", "| operation_id | shadow | manual |", "|---|---|---|"]
        lines += [f"| {op} | {shadow} | {manual} |" for op, shadow, manual in diffs]
    gate = "PASS" if not diffs else "FAIL"
    lines += ["", f"GATE={gate}"]
    report = "\n".join(lines) + "\n"
    print(report, end="")
    if args.out:
        args.out.write_text(report, encoding="utf-8")
    return 0 if gate == "PASS" else 1


if __name__ == "__main__":
    raise SystemExit(main())
