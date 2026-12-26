#!/usr/bin/env python3
"""Incremental localization sync using swappable LocalizationProvider backends (Local AI first)."""
from __future__ import annotations

import argparse
import hashlib
import json
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
LOCALES_DIR = ROOT / "Documenta.Web" / "Localization" / "locales"
GLOSSARY_PATH = ROOT / "docs" / "i18n" / "glossary.json"
TM_PATH = ROOT / "docs" / "i18n" / "translation-memory.json"

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from i18n_providers import LocalizationProvider, TranslationItem, create_provider  # noqa: E402


def _source_hash(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()[:16]


def load_en_items() -> list[TranslationItem]:
    raw = json.loads((LOCALES_DIR / "en.json").read_text(encoding="utf-8"))
    items: list[TranslationItem] = []
    for key, entry in raw.items():
        if isinstance(entry, dict):
            items.append(
                TranslationItem(
                    key=key,
                    english_text=str(entry.get("text", "")),
                    context=str(entry.get("context", "")),
                    max_length=entry.get("maxLength"),
                    tier=str(entry.get("tier", "standard")),
                )
            )
        else:
            items.append(TranslationItem(key=key, english_text=str(entry), context="", max_length=None, tier="standard"))
    return items


def sync_locale(
    locale: str,
    en_items: list[TranslationItem],
    translator: LocalizationProvider,
    judge: LocalizationProvider,
    glossary: dict,
    tm: dict,
    batch_size: int = 25,
    dry_run: bool = False,
) -> tuple[int, int]:
    catalog_path = LOCALES_DIR / f"{locale}.json"
    catalog: dict[str, str] = json.loads(catalog_path.read_text(encoding="utf-8")) if catalog_path.exists() else {}
    style_guide = glossary.get("styleGuides", {}).get(locale, "")
    tm_locale: dict[str, dict[str, str]] = tm.setdefault(locale, {})

    pending: list[TranslationItem] = []
    for item in en_items:
        h = _source_hash(item.english_text)
        cached = tm_locale.get(item.key)
        if item.key in catalog and cached and cached.get("hash") == h:
            continue
        if item.key not in catalog:
            pending.append(item)
        elif cached and cached.get("hash") != h:
            pending.append(item)

    if not pending:
        return (0, 0)

    updated = 0
    flagged = 0
    for idx in range(0, len(pending), batch_size):
        chunk = pending[idx : idx + batch_size]
        translated = translator.translate_batch(chunk, locale, glossary, style_guide)
        legal_entries = [(it, translated[it.key]) for it in chunk if it.tier == "legal" and it.key in translated]
        verdicts = judge.judge_batch(legal_entries, locale, glossary, style_guide) if legal_entries else {}

        for it in chunk:
            if it.key not in translated:
                continue
            verdict = verdicts.get(it.key)
            if verdict and not verdict.approved:
                flagged += 1
                continue
            catalog[it.key] = translated[it.key]
            tm_locale[it.key] = {"hash": _source_hash(it.english_text), "text": translated[it.key]}
            updated += 1

    if not dry_run and updated > 0:
        catalog_path.write_text(json.dumps(catalog, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return (updated, flagged)


def main() -> int:
    parser = argparse.ArgumentParser(description="Sync DocumentaWeb locale catalogs via swappable AI providers.")
    parser.add_argument("--provider", default="ollama", help="ollama (default, $0) | openrouter | openai-compatible | mock")
    parser.add_argument("--judge-provider", default=None, help="Optional separate judge provider (defaults to --provider)")
    parser.add_argument("--model", default=None, help="Translator model override")
    parser.add_argument("--judge-model", default=None, help="Judge model override")
    parser.add_argument("--base-url", default=None, help="Base URL for ollama or openai-compatible")
    parser.add_argument("--max-budget-usd", type=float, default=5.0, help="Hard USD spend cap (default: $5.00)")
    parser.add_argument("--locales", nargs="+", default=["es", "pt-BR"], help="Target locales to sync")
    parser.add_argument("--dry-run", action="store_true", help="Do not write locale files or TM")
    args = parser.parse_args()

    translator = create_provider(args.provider, model=args.model, base_url=args.base_url, max_budget_usd=args.max_budget_usd)
    judge = (
        create_provider(
            args.judge_provider,
            model=args.judge_model,
            base_url=args.base_url,
            max_budget_usd=args.max_budget_usd,
        )
        if args.judge_provider
        else translator
    )

    glossary = json.loads(GLOSSARY_PATH.read_text(encoding="utf-8"))
    tm = json.loads(TM_PATH.read_text(encoding="utf-8")) if TM_PATH.exists() else {}
    en_items = load_en_items()

    for loc in args.locales:
        updated, flagged = sync_locale(loc, en_items, translator, judge, glossary, tm, dry_run=args.dry_run)
        print(f"[{loc}] updated={updated}, flagged={flagged}, spend=${translator.estimated_spend_usd:.4f}")

    if not args.dry_run:
        TM_PATH.write_text(json.dumps(tm, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
