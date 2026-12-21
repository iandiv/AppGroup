#!/usr/bin/env python3
"""Validate AppGroup language files.

Usage:  python tools/check_languages.py [Languages_dir_or_files...]
Default: AppGroup/Languages (or ./Languages if that does not exist)

Fails (exit 1) on: invalid JSON, bad or incomplete _meta, tag not matching the
file name, empty values, non-string values, placeholder mismatch with en.json.
Warns on: keys not present in en.json.
Reports coverage per language. Missing keys never fail (fallback covers them).
"""
import json, re, sys
from collections import Counter
from pathlib import Path

META_FIELDS = ("name", "tag", "direction", "status")
DIRECTIONS = {"ltr", "rtl"}
STATUSES = {"reviewed", "draft"}
PLACEHOLDER = re.compile(r"\{\d+(?:[^{}]*)\}")


def load(path):
    with open(path, encoding="utf-8-sig") as f:   # BOM tolerated
        return json.load(f)


def placeholders(s):
    return Counter(PLACEHOLDER.findall(s))


def check_file(path, en):
    errors, warnings = [], []
    try:
        data = load(path)
    except (OSError, ValueError) as e:
        return [f"invalid JSON: {e}"], [], None
    if not isinstance(data, dict):
        return ["top level must be an object"], [], None

    meta = data.get("_meta")
    if not isinstance(meta, dict):
        errors.append("missing _meta object")
    else:
        for field in META_FIELDS:
            if not isinstance(meta.get(field), str) or not meta[field].strip():
                errors.append(f"_meta.{field} is missing or empty")
        if meta.get("direction") not in DIRECTIONS and "direction" in meta:
            errors.append("_meta.direction must be ltr or rtl")
        if meta.get("status") not in STATUSES and "status" in meta:
            errors.append("_meta.status must be reviewed or draft")
        if isinstance(meta.get("tag"), str) and meta["tag"] != path.stem:
            errors.append(f"_meta.tag '{meta['tag']}' does not match file name '{path.stem}'")

    translatable = [k for k in data if k != "_meta"]
    for key in translatable:
        value = data[key]
        if not isinstance(value, str):
            errors.append(f"{key}: value must be a string")
            continue
        if not value.strip():
            errors.append(f"{key}: empty value (delete the key to fall back to English)")
            continue
        if en is None or key not in en:
            warnings.append(f"{key}: key not present in en.json")
            continue
        if placeholders(value) != placeholders(en[key]):
            errors.append(
                f"{key}: placeholders {sorted(placeholders(value).elements())} "
                f"do not match en {sorted(placeholders(en[key]).elements())}")
    coverage = None
    if en is not None:
        total = len(en) - 1
        have = len([k for k in translatable if k in en and isinstance(data[k], str) and data[k].strip()])
        coverage = (have, total)
    return errors, warnings, coverage


def main(argv):
    targets = [Path(a) for a in argv] or [Path("AppGroup/Languages") if Path("AppGroup/Languages").is_dir() else Path("Languages")]
    files = []
    for t in targets:
        files += sorted(t.glob("*.json")) if t.is_dir() else [t]
    en_path = next((f for f in files if f.stem == "en"), None)
    if en_path is None:
        for t in targets:
            cand = (t if t.is_dir() else t.parent) / "en.json"
            if cand.exists():
                en_path = cand
                break
    if en_path is None:
        print("ERROR: en.json not found"); return 1
    en = load(en_path)

    failed = False
    for f in files:
        errors, warnings, cov = check_file(f, en)
        status = "FAIL" if errors else "ok"
        pct = f"{cov[0]}/{cov[1]} keys ({100 * cov[0] // max(cov[1], 1)}%)" if cov else ""
        print(f"{status:4} {f.name:18} {pct}")
        for w in warnings: print(f"     warning: {w}")
        for e in errors:   print(f"     ERROR:   {e}")
        failed |= bool(errors)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
