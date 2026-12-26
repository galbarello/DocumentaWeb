# Plan: Local-AI-First Localization Providers & `$5`-Capped OpenRouter Fallback

- **Status:** Proposed
- **Date:** 2026-12-26
- **Related:** [Localization Pipeline PRD](localization-pipeline.md) · [Solopreneur FinOps Plan](../finops/solopreneur-heavy-ai-operating-plan.md) · [ADR-0017](../adr/0017-byoai-multimodal-providers-and-docker-model.md) · [ADR-0026](../adr/0026-localization-foundation-and-automated-pipeline.md)

---

## 1. Goal

Run **100% Local AI first (`$0.00` spend)** for both **automated localization (`scripts/i18n-sync.py`)** and **runtime document OCR (`Documenta.Web/Ai/`)**, behind a clean swappable `LocalizationProvider` interface so **Ollama**, **LM Studio / vLLM / Docker Model Runner**, **OpenRouter** (hard-capped at **`$5.00` USD** until launch), or **Mock** can be swapped via CLI flags or configuration with zero code changes.

---

## 2. Swappable Localization Provider Interface

```mermaid
flowchart LR
    CLI["scripts/i18n-sync.py<br/>(--provider ollama | openrouter | openai-compatible | mock)"] --> IFACE["LocalizationProvider (Protocol)<br/>translate_batch() · judge_batch()"]
    IFACE --> OLL["OllamaLocalizationProvider<br/>(Default Local AI: qwen2.5:7b / qwen3:8b · $0)"]
    IFACE --> OR["OpenRouterLocalizationProvider<br/>(google/gemini-2.5-flash + qwen judge · $5 cap)"]
    IFACE --> OAI["OpenAiCompatibleLocalizationProvider<br/>(LM Studio / vLLM / Docker Model Runner)"]
    IFACE --> MOCK["MockLocalizationProvider<br/>(Deterministic CI tests · $0)"]
```

### Planned Files
1. **`scripts/i18n_providers.py`**:
   - `LocalizationProvider` (`Protocol` / ABC) exposing `translate_batch(...)`, `judge_batch(...)`, and `estimated_spend_usd`.
   - `OllamaLocalizationProvider` (default, `$0`, `http://localhost:11434/api/chat`).
   - `OpenRouterLocalizationProvider` (`https://openrouter.ai/api/v1/chat/completions`, `OPENROUTER_API_KEY`, `--max-budget-usd` circuit breaker).
   - `OpenAiCompatibleLocalizationProvider` (any OpenAI-compatible `base_url`).
   - `MockLocalizationProvider` (deterministic offline provider for CI).
2. **`docs/i18n/glossary.json` & `docs/i18n/translation-memory.json`**:
   - Locked statutory terms (`CUIT`, `CUIL`, `RUT`, `NIT`, `RFC`, `RUC`, `F.931`, `F30`, `F30-1`, `ART`, `REPSE`, `PILA`, `SCTR`, `EMO`, `eSocial`) and `(key, source_hash)` caching so unchanged keys are never re-billed.
3. **`scripts/i18n-sync.py`**:
   - Incremental sync over `locales/en.json` → `es.json`, `es-AR.json`, `es-CL.json`, `pt-BR.json` with two-model agreement for `tier: "legal"` and automatic `scripts/i18n-check.py` validation.
4. **`Documenta.Web/Ai/AiPreVerificationOptions.cs` & `TenantAiConfigService.cs`**:
   - Add `PlatformManagedProvider` / `PlatformManagedEndpoint` / `PlatformManagedApiKey` so `Growth` `ManagedOcr` can route through OpenRouter (`https://openrouter.ai/api/v1`, `google/gemini-2.5-flash`) when no direct Gemini key is present, while keeping Local Tier-0 and Ollama first.

---

## 3. Pre-Launch `$5.00` Budget Allocation

| Surface | Provider | Est. Pre-Launch Spend |
|---|---|---:|
| CI / E2E (`e2e-harness.sh`) | `mock-ai` | `$0.00` |
| Digital PDFs (`F.931`, `F30-1`, `ART`) | Local Tier-0 | `$0.00` |
| Local Dev Translations | `Ollama` (`qwen2.5:7b`) | `$0.00` |
| Final Localization Polish + Judge (`660` keys) | OpenRouter (`gemini-2.5-flash` + `qwen` judge) | `~$0.15 – $0.35` |
| 1,000+ Scanned OCR Pre-Checks | OpenRouter (`google/gemini-2.5-flash`) | `~$0.40 – $0.80` |
| **Remaining Hard-Capped Buffer** | OpenRouter Key Limit = `$5.00` | **`~$3.85+`** |
