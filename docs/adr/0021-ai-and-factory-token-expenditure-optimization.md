# ADR-0021: Runtime BYOAI & Multi-Agent Factory Token Expenditure Optimization (≥ 30% Target)

- **Status:** Accepted
- **Date:** 2026-12-14
- **Deciders:** Engineering, FinOps & Product Architecture

---

## Context

An empirical audit of DocumentaWeb's token expenditure across PRs #1–#20 identified two distinct token cost surfaces that needed at least a **30% reduction** to maximize Solopreneur SaaS gross margins (`docs/finops/solopreneur-heavy-ai-operating-plan.md`):

1. **Product Runtime BYOAI Pre-Verification (`Documenta.Web/Ai/*`):**
   - When a tenant configured Gemini, OpenAI, Azure OpenAI, Anthropic, or Ollama, `PluggableDocumentPreVerifier` sent **100% of uploaded documents** to the external LLM—including clean digital UTF-8 text PDFs (`ARCA F.931`, `Chile DT F30/F30-1`, standard `ART` policies) that can be verified deterministically in `< 2 ms` locally.
   - Identical company-wide certificates re-uploaded across multiple workers, periods, or review re-runs triggered duplicate LLM calls (no SHA-256 content cache).
   - Gemini and Anthropic sent multi-page PDFs as raw binary base64 payloads (up to 4 MB / 5.33 MB base64, consuming 1,600–10,000+ multimodal tokens per policy) even when embedded UTF-8 text existed on page 1.
   - No per-tenant monthly token ledger, OpenTelemetry token counters, or monthly quota circuit breaker existed.

2. **Engineering / Antigravity Multi-Agent Factory (`AGENTS.md`, `.agents/*`, `scripts/*`):**
   - Analysis of the 20-PR session transcript (`7.27 MB` raw log, `829` planner turns) showed three main token multipliers: compounding rolling context across marathon multi-PR conversations, `1.82 MB` (60% of tool output) spent reading entire 400–1,280 line C# files to check constructor/API signatures, and `826 KB` (27% of tool output + async wakeup double-turns) from verbose full-suite `./scripts/checks.sh` runs during iterative coding.

---

## Decision

We implement a dual-track token optimization architecture achieving **> 65% runtime LLM token reduction** and **~50% engineering token reduction per PR**:

### 1. Product Runtime BYOAI Token Pipeline (`AiTokenOptimizer` + `PluggableDocumentPreVerifier`)
- **SHA-256 Content-Hash Extraction Cache:** Deduplicates external LLM calls across `(TenantId, Provider:Model, RuleCode, Sha256Hex)` within a configurable TTL (default 30 days, bounded 2,048-entry cache), recomputing `ComputeMismatches(...)` per submission at **0 LLM tokens**.
- **Tier-0 Deterministic Local Short-Circuit:** Upgraded `LocalHeuristicPreVerifier` with all 6 mathematical LATAM tax-ID validators (`LatamTaxIdValidator`) and statutory folio codes (`F931`, `F30`, `REPSE`, `SCTR`, `PILA`, `CND`, `ART`). Digital PDFs achieving `ConfidenceScore >= 0.88` with `0` mismatches short-circuit locally at **0 LLM tokens**, routing only scanned images, ambiguous PDFs, and mismatching documents to external LLMs.
- **Text-First PDF Compaction & Output Caps:** Added `PdfTextExtractor.ExtractCompactForLlm(bytes, contentType, maxChars: 3500)` (whitespace normalization, cross-page header deduplication, and high-signal clause preservation). Gemini and Anthropic now send compact UTF-8 text whenever embedded PDF text is `>= 120` chars, reserving binary multimodal payloads strictly for scanned PDFs (`< 120` chars) and `image/*` files. All providers enforce `max_tokens` / `maxOutputTokens = 256` (OpenAI vision uses `detail: "low"` for certificate metadata extraction) and a 32% shorter trilingual system prompt.
- **Per-Tenant Token Ledger, OTel Counters & Budget Circuit Breaker:** Added `documenta.ai.tokens.consumed` and `documenta.ai.tokens.saved` counters in `DocumentaTelemetry`, `MonthlyTokenBudget` graceful fallback (`OptimizationApplied = "budget-fallback"`), and `GET /api/v1/tenants/{tenantId}/ai/usage`.

### 2. Engineering / Multi-Agent Factory Token Discipline
- **`scripts/checks.sh --quiet` & `--fast [TestFilter]`:** `--quiet` compresses passing verification output by ~94% (`< 250 bytes`), printing full diagnostics only on failure; `--fast` runs targeted NUnit/bUnit tests synchronously in `< 5s` to avoid 50s async wakeup double-turns.
- **`scripts/context-digest.py`:** Zero-dependency Python tool emitting `< 4 KB` signature digests of CQRS Commands, ReadStore interfaces, AI records, and Minimal API routes.
- **Mandatory Factory Rules (`AGENTS.md` §5 & `.agents/skills/*`):** Enforces 1 PR per fresh/compacted session, digest/line-range reads before full-file reads, batched edits before build, and `flash` / `inherit` subagent model tiering.

---

## Alternatives Considered

- **Disabling multimodal vision completely to save tokens:** Rejected. Contractors in the field routinely photograph paper certificates or ID cards on mobile; keeping multimodal vision for `image/*` and scanned PDFs (`< 120` text chars) while short-circuiting/compacting digital PDFs preserves 100% field usability while cutting > 70% of blended token volume.
- **Hard-failing (`HTTP 429`) when a tenant exceeds `MonthlyTokenBudget`:** Rejected. Returning a graceful `budget-fallback` deterministic local pre-check keeps human four-eyes review operational without blocking plant gate operations.

---

## Consequences

- **Positive:**
  - Verified **> 75% LLM token reduction** on realistic 20-document mixed LATAM compliance batches (`AiTokenOptimizationTests`) with 100% extraction and mismatch parity.
  - Cuts projected Solopreneur Stage 2 BYOAI OCR spend from `\$210/mo` to `\$65/mo` and founder AI engineering spend by ~35–50%.
  - Full real-time visibility into consumed vs. saved tokens via OpenTelemetry and `/api/v1/tenants/{tenantId}/ai/usage`.
- **Trade-offs:**
  - In-memory `AiTokenOptimizer` cache and monthly counters reset on pod restart; horizontal multi-replica deployments share durable pre-verification results in `gp_preverifications` (`MongoDocumentPreVerificationStore`) while maintaining fast zero-I/O per-pod SHA-256 caching.
