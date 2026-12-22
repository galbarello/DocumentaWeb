#!/usr/bin/env python3
"""
Deterministic i18n gate (offline, no LLM). Part of ./scripts/checks.sh.

Checks the locale catalogs in Documenta.Web/Localization/locales:
  * JSON validity, non-empty values, no unknown keys in any locale
  * full coverage for neutral locales (es, pt-BR); es-AR / es-CL are deltas over es
  * ICU placeholder / plural-argument parity with en.json, balanced braces
  * maxLength budgets declared in en.json
  * no untranslated copies (value identical to en) outside an allow-list
  * per-locale dialect rules (voseo only in es-AR, no pt-PT forms in pt-BR, ...)
  * every literal L.T("key") used in code exists in en.json
  * ratchet: hardcoded UI literals in Razor files may never increase (baseline file)
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LOCALES_DIR = ROOT / "Documenta.Web" / "Localization" / "locales"
BASELINE = ROOT / "Documenta.Web" / "Localization" / "hardcoded-baseline.json"
SOURCE_DIRS = [ROOT / "Documenta.Web"]

LOCALES = ["en", "es", "es-AR", "es-CL", "pt-BR"]
FULL_COVERAGE = ["es", "pt-BR"]

# Keys whose translation is legitimately identical to English.
IDENTICAL_OK_PREFIXES = ("locale.name.",)
IDENTICAL_OK_KEYS = {"gate.online", "gate.offline"}

DIALECT_RULES: dict[str, list[tuple[str, str]]] = {
    "es": [
        (r"\bvosotros\b", "peninsular 'vosotros'"),
        (r"\b(tenés|querés|podés|sos|vos)\b", "voseo in neutral Spanish"),
        (r"\bordenador\b", "peninsular 'ordenador' (use 'computador'/'computadora')"),
    ],
    "es-AR": [
        (r"\bvosotros\b", "peninsular 'vosotros'"),
        (r"\btú\b", "tuteo 'tú' (es-AR uses 'vos')"),
        (r"\b(ordenador|coche)\b", "peninsular vocabulary"),
    ],
    "es-CL": [
        (r"\bvosotros\b", "peninsular 'vosotros'"),
        (r"\b(vos|tenés|querés|podés|sos)\b", "voseo (es-CL UI copy uses standard tuteo)"),
        (r"\b(ordenador|coche)\b", "peninsular vocabulary"),
    ],
    "pt-BR": [
        (r"\b(utilizador|ecrã|ficheiro|telemóvel|autocarro|equipa|palavra-passe)\b", "European Portuguese form"),
    ],
}

KEY_USAGE = re.compile(r'\b(?:L|Loc|Localizer)\.T\("([^"]+)"\s*[,)]')
TEXT_NODE = re.compile(r">([^<>@{}\n]*[A-Za-z]{3,}[^<>@{}\n]*)<")
ATTR_LITERAL = re.compile(r'\b(?:title|placeholder|aria-label|alt)="([A-Za-z][^"@]{3,})"')


# ---------------------------------------------------------------------------
# catalog loading
# ---------------------------------------------------------------------------
def load_locale(code: str, errors: list[str]) -> dict[str, dict]:
    path = LOCALES_DIR / f"{code}.json"
    if not path.exists():
        errors.append(f"{code}: missing {path.relative_to(ROOT)}")
        return {}
    try:
        raw = json.loads(path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as exc:
        errors.append(f"{code}: invalid JSON ({exc})")
        return {}
    entries: dict[str, dict] = {}
    for key, value in raw.items():
        if isinstance(value, str):
            entries[key] = {"text": value}
        elif isinstance(value, dict) and isinstance(value.get("text"), str):
            entries[key] = value
        else:
            errors.append(f"{code}:{key}: value must be a string or an object with 'text'")
    return entries


# ---------------------------------------------------------------------------
# ICU argument extraction
# ---------------------------------------------------------------------------
def closing_brace(s: str, open_idx: int) -> int:
    depth = 0
    for i in range(open_idx, len(s)):
        if s[i] == "{":
            depth += 1
        elif s[i] == "}":
            depth -= 1
            if depth == 0:
                return i
    return -1


def plural_bodies(selectors: str) -> list[str]:
    bodies, i = [], 0
    while i < len(selectors):
        brace = selectors.find("{", i)
        if brace < 0:
            break
        end = closing_brace(selectors, brace)
        if end < 0:
            break
        bodies.append(selectors[brace + 1 : end])
        i = end + 1
    return bodies


def icu_args(text: str) -> set[str]:
    names: set[str] = set()
    i = 0
    while i < len(text):
        if text[i] != "{":
            i += 1
            continue
        end = closing_brace(text, i)
        if end < 0:
            break
        inner = text[i + 1 : end]
        comma = inner.find(",")
        names.add((inner if comma < 0 else inner[:comma]).strip())
        if comma >= 0:
            rest = inner[comma + 1 :].lstrip()
            if rest.startswith("plural,"):
                for body in plural_bodies(rest[len("plural,") :]):
                    names |= icu_args(body)
        i = end + 1
    return names


def balanced(text: str) -> bool:
    depth = 0
    for ch in text:
        depth += ch == "{"
        depth -= ch == "}"
        if depth < 0:
            return False
    return depth == 0


# ---------------------------------------------------------------------------
# checks
# ---------------------------------------------------------------------------
def check_catalogs(errors: list[str]) -> dict[str, dict[str, dict]]:
    catalogs = {code: load_locale(code, errors) for code in LOCALES}
    en = catalogs["en"]
    if not en:
        return catalogs

    for code in LOCALES:
        for key, entry in catalogs[code].items():
            text = entry["text"]
            if not text.strip():
                errors.append(f"{code}:{key}: empty text")
            if not balanced(text):
                errors.append(f"{code}:{key}: unbalanced braces")
            if code == "en":
                continue
            if key not in en:
                errors.append(f"{code}:{key}: key does not exist in en.json")
                continue
            if icu_args(text) != icu_args(en[key]["text"]):
                errors.append(
                    f"{code}:{key}: placeholders {sorted(icu_args(text))} != en {sorted(icu_args(en[key]['text']))}"
                )
            if text == en[key]["text"] and len(text) > 3 and key not in IDENTICAL_OK_KEYS \
                    and not key.startswith(IDENTICAL_OK_PREFIXES) and not en[key].get("keep"):
                errors.append(f"{code}:{key}: untranslated (identical to en)")

    for code in FULL_COVERAGE:
        for key in en:
            if key not in catalogs[code]:
                errors.append(f"{code}:{key}: missing translation")

    for code in LOCALES:
        for key, entry in catalogs[code].items():
            limit = en.get(key, {}).get("maxLength")
            if limit and len(entry["text"]) > int(limit):
                errors.append(f"{code}:{key}: {len(entry['text'])} chars exceeds maxLength {limit}")
            for pattern, why in DIALECT_RULES.get(code, []):
                if re.search(pattern, entry["text"], re.IGNORECASE):
                    errors.append(f"{code}:{key}: dialect rule violated - {why}: {entry['text']!r}")
    return catalogs


def source_files(*suffixes: str):
    for base in SOURCE_DIRS:
        for path in base.rglob("*"):
            parts = set(path.parts)
            if path.suffix in suffixes and not ({"bin", "obj", "wwwroot"} & parts):
                yield path


def check_key_usage(en: dict[str, dict], errors: list[str]) -> int:
    used = 0
    for path in source_files(".razor", ".cs"):
        for match in KEY_USAGE.finditer(path.read_text(encoding="utf-8", errors="replace")):
            used += 1
            if match.group(1) not in en:
                errors.append(f"{path.relative_to(ROOT)}: uses unknown i18n key {match.group(1)!r}")
    return used


def count_hardcoded() -> dict[str, int]:
    counts: dict[str, int] = {}
    for path in source_files(".razor"):
        text = path.read_text(encoding="utf-8", errors="replace")
        code_idx = text.find("@code")
        markup = text if code_idx < 0 else text[:code_idx]
        markup = re.sub(r"<(script|style)\b.*?</\1>", "", markup, flags=re.DOTALL | re.IGNORECASE)
        n = len(TEXT_NODE.findall(markup)) + len(ATTR_LITERAL.findall(markup))
        if n:
            counts[str(path.relative_to(ROOT))] = n
    return dict(sorted(counts.items()))


def check_ratchet(update: bool, errors: list[str]) -> tuple[int, int]:
    current = count_hardcoded()
    total = sum(current.values())
    if update:
        BASELINE.write_text(json.dumps({"files": current}, indent=2) + "\n", encoding="utf-8")
        return total, total
    if not BASELINE.exists():
        errors.append(f"missing {BASELINE.relative_to(ROOT)} (run with --update-baseline)")
        return total, 0
    baseline = json.loads(BASELINE.read_text(encoding="utf-8")).get("files", {})
    for path, count in current.items():
        allowed = baseline.get(path, 0)
        if count > allowed:
            errors.append(
                f"{path}: {count} hardcoded UI literals (baseline {allowed}); move new text to locales/en.json and use L.T(...)"
            )
    return total, sum(baseline.values())


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--update-baseline", action="store_true", help="rewrite the hardcoded-literal baseline")
    parser.add_argument("--quiet", action="store_true")
    args = parser.parse_args()

    errors: list[str] = []
    catalogs = check_catalogs(errors)
    used = check_key_usage(catalogs.get("en", {}), errors)
    total, baseline_total = check_ratchet(args.update_baseline, errors)

    if errors:
        print(f"FAILED: i18n gate found {len(errors)} problem(s):", file=sys.stderr)
        for e in errors:
            print(f"  - {e}", file=sys.stderr)
        return 1

    en_count = len(catalogs["en"])
    cover = ", ".join(
        f"{c} {100 * len(catalogs[c]) // max(en_count, 1)}%" if c in FULL_COVERAGE else f"{c} +{len(catalogs[c])} delta"
        for c in LOCALES[1:]
    )
    print(
        f"i18n gate OK: {en_count} keys | {cover} | {used} key usages | "
        f"hardcoded UI literals {total} (baseline {baseline_total})"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
