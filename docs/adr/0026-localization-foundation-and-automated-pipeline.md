# ADR-0026: Localization Foundation — JSON Catalogs, Regional Fallback Chains & Automated Pipeline

- **Status:** Accepted
- **Date:** 2026-12-15

## Context

Localization was a ~35-key in-code dictionary (`en`/`es`/`pt-BR`), every `es-*` tag collapsed into one `es`, the language was never persisted, and ~550 UI literals (heuristic count) are still hardcoded English. We need a fully automated pipeline for **EN, PT-BR, ES-AR (rioplatense, voseo) and ES-CL (Chilean, tuteo)**. Chiseled .NET images run in globalization-invariant mode, so `CultureInfo` data cannot be trusted for formatting.

## Decision

1. **Catalogs:** JSON files in `Documenta.Web/Localization/locales/` embedded in the assembly. `en.json` is the source of truth (entries carry `context`, `maxLength`, `tier`); `es.json` and `pt-BR.json` are complete; `es-AR.json` / `es-CL.json` contain only **deltas** over `es`.
2. **Fallback chains:** `es-AR → es → en`, `es-CL → es → en`, `pt-BR → en`. A missing key returns the key itself (visible, never blank).
3. **Messages:** minimal ICU subset (`{arg}`, `{n, plural, =0 one other}` with `#`), locale-aware numbers/dates, CLDR plural rules (pt-BR treats 0 as singular).
4. **Formatting:** explicit per-locale date/number/currency rules in `AppLocale` (no ICU dependency).
5. **Resolution & persistence:** `documenta.lang` cookie (set by `GET /set-language`, local-redirect only) → `Accept-Language` (q-values) → `en`. `App.razor` resolves it, sets `<html lang>` and passes it to the interactive root (`Routes`), so it survives prerender → circuit. A 5-locale `<select>` replaces the cycle button.
6. **Deterministic gate:** `scripts/i18n-check.py` (in `checks.sh`) enforces parity, ICU placeholder equality, `maxLength`, no untranslated copies, per-locale dialect rules, valid `L.T("key")` usages, and a **ratchet** that forbids increasing hardcoded UI literals per Razor file (`hardcoded-baseline.json`).
7. **Decisions from the user:** informal register everywhere (vos in AR, tú in CL), neutral `es` base kept (reused for MX/CO/PE), JSON catalogs, Gemini as the default translation engine validated by a bake-off against Qwen and others, translation changes arrive as **separate review PRs**.

## Alternatives Considered

- **`.resx` + `IStringLocalizer`:** rejected; poor diffs for LLM/automation, no per-key metadata.
- **ICU library (SmartFormat / MessageFormat.NET):** deferred; the subset we need is ~150 lines and keeps the build offline and dependency-free. Revisit if select/ordinal are needed.
- **`CultureInfo`-based formatting:** rejected; chiseled images are invariant-globalization.
- **Typed `LocKeys` source generator:** replaced for now by the key-usage check in `i18n-check.py`.

## Consequences

### Positive
- New languages/variants are a new JSON file plus an `AppLocale` entry; regional variants stay tiny.
- No new raw literals can enter Razor files; progress on extraction is measurable.

### Trade-offs & Follow-ups
- Roadmap (separate PRs): **PR 2** extract the remaining literals, API errors, exports, notifications and WhatsApp prompts; **PR 3** translation engine (`i18n-sync.py`, glossary, style guides, translation memory, `i18n-bakeoff.py`, judge, pseudo-locale) opening its own review PRs; **PR 4** WhatsApp locale detection/templates (Meta has no `es_CL`), PWA offline bundles, country-pack catalog keys, per-locale render tests and a Localization dimension in the code-health gate.
- Time-zone display (Buenos Aires / Santiago / São Paulo) needs tzdata in the chiseled image; deferred to PR 4.
