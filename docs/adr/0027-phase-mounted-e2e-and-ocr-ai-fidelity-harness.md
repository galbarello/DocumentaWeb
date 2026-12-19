# ADR-0027: Phase-Mounted Black-Box E2E Functional & OCR/AI Fidelity Test Harness

- **Status:** Accepted
- **Date:** 2026-12-19

## Context

Unit tests, bUnit component tests, MongoDB integration tests, and container startup probes verify individual layers, but do not continuously validate end-to-end functional workflows across all mounted phases against the live chiseled Docker stack — nor do they measure **OCR extraction fidelity** and **AI automatic pre-verification accuracy** (policy numbers, host CUIT/RUT matching, statutory clause detection, scanned raster image vision routing, SHA-256 caching, and the four-eyes non-auto-approval boundary) as new phases ship.

## Decision

1. **Auto-Discovering Phase-Mounted E2E Runner (`e2e/run_e2e.py` + `e2e/phases/`):**
   - Executes black-box HTTP/API/Docker verification suites against the real mounted stack (`compose.yaml` + `compose.ci.yaml` + `compose.e2e.yaml` on dynamic loopback ports).
   - Auto-discovers `e2e/phases/phase_NN_*.py` modules in order. Every new delivered phase mounts its E2E verification simply by adding a `phase_NN_<slug>.py` file.
   - Initial 6 mounted suites cover: Core Health/CQRS/Security Headers (`01`), Multi-Tenant Auth/Refresh Replay/Invites/RBAC (`02`), GatePass Clearance/S3/Four-Eyes/ES256 QR/Muster (`03`), Equipment Checklists `MaintenanceHold`/Alerts/Signed Auditor ZIP (`04`), **OCR Fidelity & AI Automatic Checks (`05`)**, and LATAM Packs/Payment Clearance/WhatsApp HMAC/5-Locale i18n (`06`).
2. **Golden Compliance Corpus & Dual-Mode OCR/AI Fidelity Gate (`e2e/fixtures/generate_corpus.py` + `e2e/mock_ai_server.py`):**
   - Deterministically generates real binary PDF 1.4 documents (parsed natively by `PdfPig`) and crisp bitmap-rendered raster PNG scans (legible to real multimodal vision models) with `ground-truth.json`.
   - **Default CI Mode (`--ai-mode mock`, `\$0`):** Routes image scans to a lightweight Python Ollama/OpenAI-compatible mock sidecar (`mock-ai`) verifying real HTTP base64 vision payloads, `max_tokens <= 256`, `100%` Tier-0 zero-token short-circuit on digital PDFs, SHA-256 content cache hits, `100%` safety-critical mismatch/statutory failure recall, and `0` four-eyes auto-approval violations.
   - **Live/Ollama Benchmark Mode (`--ai-mode ollama` or `--ai-mode live`):** Runs the exact same corpus against a real multimodal model and enforces quantitative accuracy gates (`Policy >= 90%`, `Tax ID >= 95%`, `Expiry >= 95%`, `Mismatch Recall = 100%`, `Auto-Approval Violations = 0`) outputting `e2e/results/e2e-report.{json,md}`.
3. **Wired into Pre-Merge CI (`./scripts/ci-local.sh` Stage 4):**
   - Runs automatically on every pre-merge gate (`./scripts/e2e-harness.sh --no-build`), reusing the chiseled `documenta-web:ci-local` image built in Stage 3.

## Alternatives Considered

- **Mocking `IEventStore`/`IDocumentPreVerifier` in NUnit Only:** Rejected because it misses real HTTP routing, chiseled container networking, MinIO S3 multipart uploads, `PdfPig` binary parsing, and BYOAI HTTP wire contracts.
- **Calling Paid Cloud Vision APIs on Every PR:** Rejected for Solopreneur FinOps predictability and CI determinism; reserved for opt-in `--ai-mode live` / `--ai-mode ollama` release audits.

## Consequences

### Positive
- Every phase merge is continuously regression-tested end-to-end across all previously mounted phases plus OCR/AI accuracy and safety invariants at `\$0` CI API cost.

### Trade-offs & Follow-ups
- Future phases (Localization PRs 2–4, LATAM L3 `MX`/`CO`/`PE`, L4 `BR`/ClamAV) must append their corresponding `e2e/phases/phase_NN_*.py` suite and golden fixtures.
