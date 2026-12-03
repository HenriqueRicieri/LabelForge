"""Regenerates src/LabelForge.Core/Zpl/gs1-ai-catalog.json.

Reads the official GS1 Barcode Syntax Dictionary
(https://github.com/gs1/gs1-syntax-dictionary, Apache-2.0) and exports the
machine-readable Application Identifier table: code, title, FNC1 separator rule,
length bounds, numeric-only flag, Mod-10 check-digit index, YYMMDD/YYMMD0 date
format, and mandatory/exclusive AI pair rules (req/ex).

The generated JSON is committed and embedded in LabelForge.Core, so this script
is only needed to refresh the catalog against a newer GS1 General Specifications
release. Requires only the Python standard library.

Usage:
  python scripts/export_gs1_catalog.py [path-to-gs1-syntax-dictionary.txt]
"""

import json
import re
import sys
import urllib.request
from pathlib import Path

SOURCE_RELEASE = "2026-01-27"
GS1_GEN_SPEC_NOTE = "GS1 Barcode Syntax Dictionary 2026-01-27 (GS1 General Specifications)"
DEFAULT_URL = f"https://raw.githubusercontent.com/gs1/gs1-syntax-dictionary/{SOURCE_RELEASE}/gs1-syntax-dictionary.txt"
OUTPUT = Path(__file__).resolve().parent.parent / "src" / "LabelForge.Core" / "Zpl" / "gs1-ai-catalog.json"

COMP_RE = re.compile(r"^(\[)?([NXYZ])(\.\.)?(\d+)(?:,([^\]]+))?(\])?$")
RANGE_RE = re.compile(r"^(\d+)-(\d+)$")


def expand_ais(ai_token: str) -> list[str]:
    match = RANGE_RE.match(ai_token)
    if not match:
        return [ai_token]
    start_s, end_s = match.group(1), match.group(2)
    width = len(start_s)
    return [str(n).zfill(width) for n in range(int(start_s), int(end_s) + 1)]


def parse_line(line: str) -> list[dict]:
    title = ""
    if "#" in line:
        body, title = line.split("#", 1)
        title = title.strip()
    else:
        body = line
    tokens = body.split()
    if len(tokens) < 2:
        return []

    ai_token = tokens[0]
    idx = 1
    flags = ""
    if idx < len(tokens) and all(c in "*!?\"$%&'()+,-./:;<=>@[\\]^_`{|}~" for c in tokens[idx]):
        flags = tokens[idx]
        idx += 1

    components = []
    attributes = []
    for tok in tokens[idx:]:
        if COMP_RE.match(tok):
            components.append(tok)
        else:
            attributes.append(tok)

    if not components:
        return []

    requires_fnc1 = "*" not in flags
    numeric_only = True
    min_len = 0
    max_len = 0
    all_fixed = True
    offset = 0
    check_digit_index = -1
    date_format = None
    date_offset = -1

    for comp in components:
        m = COMP_RE.match(comp)
        assert m is not None
        optional = m.group(1) == "["
        ctype = m.group(2)
        is_var = m.group(3) == ".."
        size = int(m.group(4))
        linters = [x.strip() for x in (m.group(5) or "").split(",") if x.strip()]

        if ctype != "N":
            numeric_only = False

        comp_min = 0 if optional else (1 if is_var else size)
        comp_max = size
        if optional or is_var:
            all_fixed = False

        if "csum" in linters and not is_var and not optional:
            check_digit_index = offset + size - 1

        if date_format is None and not optional and not is_var and size == 6:
            if "yymmd0" in linters:
                date_format = "yymmd0"
                date_offset = offset
            elif "yymmdd" in linters:
                date_format = "yymmdd"
                date_offset = offset

        min_len += comp_min
        max_len += comp_max
        offset += size

    exact_len = max_len if all_fixed else 0

    req_groups = []
    excludes = []
    for attr in attributes:
        if attr.startswith("req="):
            req_groups.append(attr[4:].split(","))
        elif attr.startswith("ex="):
            excludes.extend(attr[3:].split(","))

    entries = []
    for code in expand_ais(ai_token):
        entry = {
            "code": code,
            "name": title or f"Application Identifier {code}",
            "requiresFnc1": requires_fnc1,
            "exactLength": exact_len,
            "minLength": min_len,
            "maxLength": max_len,
            "numericOnly": numeric_only,
        }
        if check_digit_index >= 0:
            entry["checkDigitIndex"] = check_digit_index
        if date_format is not None:
            entry["dateFormat"] = date_format
            if date_offset > 0:
                entry["dateOffset"] = date_offset
        if req_groups:
            entry["requires"] = req_groups
        if excludes:
            entry["excludes"] = excludes
        entries.append(entry)

    return entries


def generate(source_path: str | None) -> None:
    if source_path:
        raw = Path(source_path).read_text(encoding="utf-8")
    else:
        with urllib.request.urlopen(DEFAULT_URL) as resp:
            raw = resp.read().decode("utf-8")

    entries = []
    for line in raw.splitlines():
        stripped = line.strip()
        if not stripped or stripped.startswith("#"):
            continue
        entries.extend(parse_line(stripped))

    # Deduplicate keeping first occurrence and sort by code length then lexicographically.
    seen = set()
    unique = []
    for e in entries:
        if e["code"] not in seen:
            seen.add(e["code"])
            unique.append(e)
    unique.sort(key=lambda e: (len(e["code"]), e["code"]))

    entry_lines = ",\n".join(
        "    " + json.dumps(e, separators=(", ", ": "), ensure_ascii=False)
        for e in unique
    )
    content = (
        "{\n"
        f'  "sourceRelease": {json.dumps(SOURCE_RELEASE)},\n'
        f'  "specification": {json.dumps(GS1_GEN_SPEC_NOTE)},\n'
        f'  "sourceUrl": {json.dumps(DEFAULT_URL)},\n'
        '  "entries": [\n'
        f"{entry_lines}\n"
        "  ]\n"
        "}\n"
    )
    OUTPUT.write_text(content, encoding="utf-8", newline="\n")
    print(f"{len(unique)} GS1 AI entries ({SOURCE_RELEASE}) -> {OUTPUT}")


if __name__ == "__main__":
    generate(sys.argv[1] if len(sys.argv) > 1 else None)
