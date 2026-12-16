# Automated Pluricentric Localization Pipeline Specification (PRD & Runbook)

- **Status:** Accepted & In Execution (**PR 1 Merged in PR #27 & #28** · PRs 2–4 Queued)
- **Date:** 2026-12-15
- **Governing ADR:** [ADR-0026](../adr/0026-localization-foundation-and-automated-pipeline.md)
- **Related Docs:** [PRD.md](../PRD.md) · [Pan-LATAM Expansion Plan](../strategy/latam-expansion-plan.md) · [Solopreneur FinOps Plan](../finops/solopreneur-heavy-ai-operating-plan.md)

---

## 1. Product Goal & Confirmed Architecture Decisions

Deliver a **100% automated, CI-enforced localization pipeline** across every user-facing surface of **Documenta GatePass** for:

| Locale | Fallback Chain | Register & Dialect Rules | Primary Markets |
|---|---|---|---|
| `en` | `en` | Source of truth (`context`, `maxLength`, `tier` metadata) | Global / International tenants |
| `pt-BR` | `pt-BR → en` | Informal Brazilian Portuguese (strictly blocks `pt-PT` forms like *utilizador*, *ecrã*, *ficheiro*) | Brazil (Wave 3) |
| `es` | `es → en` | Neutral Latin American Spanish base (blocks Peninsular *vosotros* / *ordenador* and voseo) | Shared base + Wave 2 (`MX`, `CO`, `PE`) |
| `es-AR` | `es-AR → es → en` | **Informal Rioplatense voseo** (*ingresá*, *tenés*, *cambiá*, *subí*; blocks *tú* and *vosotros*) — stores **deltas only** over `es` | Argentina & Uruguay (Wave 1) |
| `es-CL` | `es-CL → es → en` | **Informal standard written Chilean Spanish (tuteo)** (*ingresa*, *tienes*, Chilean statutory/industrial lexicon; avoids colloquial *cachái* slang and voseo) — stores **deltas only** over `es` | Chile (Wave 1) |

### Confirmed Design Decisions
1. **Translation Engine & Bake-Off:** **Gemini Flash** is the default translator (with a separate model family as judge so no model grades itself), empirically benchmarked via `scripts/i18n-bakeoff.py` against **Qwen-MT**, **Qwen3** (via OpenRouter / self-hosted), and **GPT / Claude** judge candidates on a ~150-string golden set.
2. **Catalog Format:** Embedded JSON catalogs (`Documenta.Web/Localization/locales/*.json`) with ICU MessageFormat subset (`{arg}` + `{count, plural, =0 {..} one {..} other {..}}`) and explicit ICU-independent date/number/currency rules in `AppLocale` (compatible with chiseled `.NET 10` globalization-invariant containers).
3. **Register:** **Informal** across contractor and app surfaces (`vos` in `es-AR`, `tú` in `es-CL`, `você` in `pt-BR`).
4. **Shared Neutral `es` Base:** Retained so `es-AR` and `es-CL` stay small delta files and Wave 2 (`MX`, `CO`, `PE`) plugs in with minimal country deltas.
5. **PR Autonomy:** Automated translation sync (`scripts/i18n-sync.py`) opens **separate review PRs** rather than mutating feature branches silently.

---

## 2. Pipeline Architecture & Deterministic Gates

```mermaid
flowchart LR
    SRC["locales/en.json<br/>(source + metadata)"] --> SYNC["scripts/i18n-sync.py<br/>LLM translate + cross-model judge"]
    GLOS["docs/i18n/glossary.json<br/>+ style guides + TM"] --> SYNC
    SYNC --> PR["Opens Separate Review PR<br/>(locales/*.json + TM)"]
    PR --> GATE["scripts/i18n-check.py<br/>(Offline Deterministic Gate in checks.sh)"]
    GATE --> CI["./scripts/ci-local.sh<br/>(ci/pre-merge-gate)"]
```

- **CI Never Calls an LLM:** Generation (`i18n-sync.py`) and verification (`i18n-check.py`) are strictly separated so CI remains offline, fast (`< 1s`), free, and 100% deterministic.
- **Enforced Offline Checks (`scripts/i18n-check.py`):**
  1. Valid JSON, non-empty strings, balanced `{}` braces, and zero orphan keys outside `en.json`.
  2. 100% key coverage in `es.json` and `pt-BR.json`; subset delta validation for `es-AR.json` and `es-CL.json`.
  3. Exact ICU placeholder and plural-argument parity with `en.json`.
  4. `maxLength` character budget enforcement per key.
  5. Untranslated-copy detection (flags values identical to `en.json` outside explicit allow-list).
  6. Regex dialect linters per locale (`es`, `es-AR`, `es-CL`, `pt-BR`).
  7. Static code verification that every `L.T("...")` key exists in `en.json`.
  8. **Hardcoded-Literal Ratchet (`hardcoded-baseline.json`):** Fails the build if any Razor component adds a new raw UI text node or literal `title`/`placeholder`/`aria-label`/`alt` attribute.
- **`tier: legal` Two-Model Agreement:** Statutory banners and rejection/access-denied copy (`tier: "legal"`) require translator + independent judge consensus before passing `i18n-sync.py`.

---

## 3. Surfaces Covered Across the 4 Sequential PRs

| PR | Status | Scope & Deliverables |
|---|---|---|
| **PR 1 — Foundation** | **MERGED** ([PR #27](https://github.com/galbarello/DocumentaWeb/pull/27), [PR #28](https://github.com/galbarello/DocumentaWeb/pull/28)) | `AppLocale`, `LocaleCatalog`, `MessageFormatter`, `UiLocalizer`, `LocaleResolver` (`documenta.lang` cookie → `Accept-Language` → `en`), `GET /set-language`, 5-locale UI selector, `scripts/i18n-check.py` wired into `checks.sh` (551-literal ratchet baseline), 35 unit/endpoint tests, [ADR-0026](../adr/0026-localization-foundation-and-automated-pipeline.md), and FinOps OpEx update. |
| **PR 2 — Full Extraction** | **NEXT** *(no API keys needed)* | Extract all 551 hardcoded Razor UI strings across 27 pages, `DomainError` API `ProblemDetails` messages (`error.<code>` localized via `Accept-Language`), CSV/audit export headers, email/webhook notification templates, and `WhatsAppPrompts.cs` switches into `locales/en.json`; ratchet baseline drops to `0`. |
| **PR 3 — Translation Engine & Bake-Off** | **Queued** *(uses Gemini + OpenRouter keys)* | `docs/i18n/glossary.json` (locked statutory terms: `CUIT`, `CUIL`, `RUT`, `F.931`, `F30`, `F30-1`, `ART`, `REPSE`, `PILA`, `SCTR`), per-locale style guides, committed translation memory, `scripts/i18n-bakeoff.py` (~150-string golden set comparing Gemini Flash/Pro, Qwen-MT, Qwen3, GPT/Claude judge → `docs/i18n/bakeoff-report.md`), `scripts/i18n-sync.py` opening separate translation PRs, pseudo-locale `en-XA`, and first complete generated `es`, `es-AR`, `es-CL`, `pt-BR` catalogs. |
| **PR 4 — Omnichannel Surfaces & Health Gate** | **Queued** | WhatsApp phone-prefix locale auto-detection (`+54` → `es-AR`, `+56` → `es-CL` in-session / `es` for proactive Meta templates since Meta has no `es_CL` template code, `+55` → `pt-BR`), offline PWA service-worker locale bundle precaching, `LatamCountryPacks` localized rule names/descriptions, per-locale bUnit render tests, and a dedicated **Localization** dimension in `scripts/code-health-gate.py`. |

---

## 4. FinOps & Key Sourcing Summary

- **Required Keys (for PR 3 onward):**
  1. **Google AI Studio (`GEMINI_API_KEY`):** Default Gemini Flash translator (paid billing link recommended for production privacy; Batch API offers 50% discount).
  2. **OpenRouter (`OPENROUTER_API_KEY`):** Prepaid hard-capped credits covering Qwen3 variants and cross-vendor GPT / Claude judge models under a single key.
  3. **Alibaba Cloud Model Studio (`DASHSCOPE_API_KEY`, Optional):** Only if testing `qwen-mt-turbo` / `qwen-mt-plus` directly in the bake-off.
- **Cost Impact (recorded in [solopreneur-heavy-ai-operating-plan.md](../finops/solopreneur-heavy-ai-operating-plan.md)):**
  - **One-Time Bake-Off + Initial Full Run (~1,500 strings × 4 locales):** `~$5 – $15` total.
  - **Steady-State Monthly OpEx (Incremental via Translation Memory):** `$3/mo` (Stage 0) → `$5/mo` (Stage 1) → `$8/mo` (Stage 2).
