#!/usr/bin/env python3
"""
Mechanical Razor literal extractor (Localization PR 2, ADR-0026).

Rewrites hardcoded UI text nodes / title|placeholder|aria-label|alt attributes in Razor markup into
`@L.T("key")` calls, appends the English source strings to locales/en.json (with context + maxLength budget),
injects `@inject IUiLocalizer L` when missing, and optionally emits a pending-translation JSON for es / pt-BR.

Usage:
  python3 scripts/i18n-extract.py [--dry-run] [--files A.razor B.razor ...] [--pending OUT.json]
Idempotent: already-converted literals are no longer matched by the deterministic gate regexes.
"""
from __future__ import annotations

import argparse
import html
import json
import math
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LOCALES_DIR = ROOT / "Documenta.Web" / "Localization" / "locales"
SRC = ROOT / "Documenta.Web"

# Must stay in sync with scripts/i18n-check.py (lookaround variants so replacement never swallows delimiters).
TEXT_NODE = re.compile(r"(?<=>)([^<>@{}\n]*[A-Za-z]{3,}[^<>@{}\n]*)(?=<)")
ATTR_LITERAL = re.compile(r'\b(title|placeholder|aria-label|alt)="([A-Za-z][^"@]{3,})"')
BLOCKS = re.compile(r"(<(?:script|style)\b.*?</(?:script|style)>)", re.DOTALL | re.IGNORECASE)
INJECT_RE = re.compile(r"^@inject\s+IUiLocalizer\s+L\b", re.MULTILINE)


def lower_camel(name: str) -> str:
    return name[:1].lower() + name[1:]


def slugify(text: str) -> str:
    words = re.findall(r"[A-Za-z0-9]+", text)[:6]
    if not words:
        return "text"
    slug = words[0].lower()[:24]
    for w in words[1:]:
        if len(slug) + len(w) > 26:
            break
        slug += w.capitalize()
    return slug


def budget(text: str) -> int:
    return max(24, math.ceil(len(text) * 1.8) + 8)


def page_prefix(path: Path) -> str:
    name = path.stem
    if name == "_Imports":
        name = "imports"
    return lower_camel(name)


def process(path: Path, catalog: dict, dry: bool) -> tuple[int, str]:
    text = path.read_text(encoding="utf-8")
    code_idx = text.find("@code")
    markup, tail = (text, "") if code_idx < 0 else (text[:code_idx], text[code_idx:])
    prefix = page_prefix(path)
    seen: dict[str, str] = {}
    new_entries = 0

    def key_for(value: str, kind: str) -> str:
        nonlocal new_entries
        if value in seen:
            return seen[value]
        base = f"{prefix}.{slugify(value)}"
        key, n = base, 2
        while key in catalog and catalog[key]["text"] != value:
            key = f"{base}{n}"
            n += 1
        if key not in catalog:
            catalog[key] = {
                "text": value,
                "context": f"{path.stem} {kind}",
                "maxLength": budget(value),
            }
            new_entries += 1
        seen[value] = key
        return key

    def sub_text(m: re.Match) -> str:
        raw = m.group(1)
        lead = raw[: len(raw) - len(raw.lstrip())]
        trail = raw[len(raw.rstrip()):]
        value = re.sub(r"\s+", " ", html.unescape(raw.strip()))
        if not re.search(r"[A-Za-z]{3,}", value) or "{" in value or "}" in value:
            return raw
        return f'{lead}@L.T("{key_for(value, "text")}"){trail}'

    def sub_attr(m: re.Match) -> str:
        value = re.sub(r"\s+", " ", html.unescape(m.group(2).strip()))
        if "{" in value or "}" in value:
            return m.group(0)
        return f'{m.group(1)}="@L.T("{key_for(value, m.group(1) + " attribute")}")"'

    parts = BLOCKS.split(markup)
    for i, seg in enumerate(parts):
        if i % 2 == 1:  # script/style block
            continue
        seg = TEXT_NODE.sub(sub_text, seg)
        seg = ATTR_LITERAL.sub(sub_attr, seg)
        parts[i] = seg
    markup = "".join(parts)

    out = markup + tail
    if new_entries and not INJECT_RE.search(out):
        # insert after the last leading directive line (@page/@using/@inherits/@rendermode/@attribute/@implements/@inject)
        lines = out.split("\n")
        idx = 0
        for j, line in enumerate(lines):
            if re.match(r"^@(page|using|inherits|rendermode|attribute|implements|inject|namespace|layout|typeparam)\b", line):
                idx = j + 1
            elif line.strip() == "":
                continue
            else:
                break
        lines.insert(idx, "@inject IUiLocalizer L")
        out = "\n".join(lines)
    if not dry and out != text:
        path.write_text(out, encoding="utf-8")
    return new_entries, out


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--files", nargs="*")
    ap.add_argument("--pending", help="write {key: english} for keys added in this run")
    args = ap.parse_args()

    en_path = LOCALES_DIR / "en.json"
    catalog: dict = json.loads(en_path.read_text(encoding="utf-8"))
    before = set(catalog)

    if args.files:
        files = [ROOT / f if not Path(f).is_absolute() else Path(f) for f in args.files]
    else:
        files = sorted(p for p in SRC.rglob("*.razor") if not ({"bin", "obj", "wwwroot"} & set(p.parts)))

    total = 0
    for f in files:
        n, _ = process(f, catalog, args.dry_run)
        if n:
            print(f"{f.relative_to(ROOT)}: +{n} keys")
        total += n

    if not args.dry_run:
        # one entry per line, matching the existing catalog style
        lines = [f"  {json.dumps(k)}: {json.dumps(v, ensure_ascii=False)}" for k, v in catalog.items()]
        en_path.write_text("{\n" + ",\n".join(lines) + "\n}\n", encoding="utf-8")
    if args.pending:
        pending = {k: catalog[k]["text"] for k in catalog if k not in before}
        Path(args.pending).write_text(json.dumps(pending, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"total new keys: {total}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
