# ADR-0017: BYOAI Multi-Provider Architecture, Encrypted Tenant Keys, Multimodal Vision & Self-Hosted Docker Model

- **Status:** Accepted
- **Date:** 2026-12-13
- **Deciders:** DocumentaWeb Architecture & Product Team

## Context

Phase 7 (ADR-0016) introduced an advisory AI pre-verification assistant backed by a global `AiPreVerification` appsettings section (`Local`, `Gemini`, `OpenAiCompatible`). Enterprise industrial buyers immediately surfaced two competing requirements:

1. **Data-Sovereign / Air-Gapped Plants** require zero PII egress to cloud LLM APIs while still needing OCR on contractor smartphone photos (`image/jpeg`, `image/png`) and scanned certificates—which regex alone cannot read.
2. **Multi-Tenant Enterprise SaaS & Corporate Cloud Buyers** want each Host Tenant to **Bring Your Own AI (BYOAI)**—connecting their approved Azure OpenAI, Google Gemini, Anthropic Claude, OpenAI, or internal Ollama/vLLM gateway with their own API keys, endpoints, and domain instructions, without restarting containers.

## Decision

We upgrade Documenta GatePass to a full **BYOAI ("Bring Your Own AI")** platform with an opt-in **tailor-made self-hosted Docker model overlay**:

### 1. Per-Tenant Encrypted AI Configuration (`gp_ai_configs`)
- Add `AiProviderKind` (`Local`, `Ollama`, `OpenAiCompatible`, `AzureOpenAi`, `Gemini`, `Anthropic`), `TenantAiProviderConfig`, `TenantAiProviderConfigView`, and `ITenantAiConfigStore` (`MongoTenantAiConfigStore` + `InMemoryTenantAiConfigStore`).
- Encrypt all tenant API keys at rest via **AES-256-GCM** (`AiSecretProtector`, HKDF-SHA256 key derivation from `AiPreVerification:EncryptionKey` with domain-separated fallback). Raw or encrypted keys are never returned by `GET /api/v1/tenants/{tid}/ai/config`—only `HasApiKey` and a masked `ApiKeyHint`.
- Expose management APIs (`GET/PUT/DELETE /api/v1/tenants/{tid}/ai/config`, `POST /api/v1/tenants/{tid}/ai/test`) and a dedicated HostAdmin Blazor configuration page at `/host/ai` (`HostAiSettings.razor`) plus an active provider indicator badge on `HostReviews.razor`.

### 2. SSRF & Air-Gap Security Guardrails (`AiEndpointSecurityGuard`)
- Always block cloud metadata hosts/IPs (`169.254.169.254`, `169.254.170.2`, `metadata.google.internal`, `fd00:ec2::254`).
- Require HTTPS for external endpoints unless explicitly overridden (`AllowInsecureHttpEndpoints`).
- Support `AllowPrivateNetworkEndpoints` (default `true` for Docker internal `ai-model:11434` / VPC gateways; set `false` for public multi-tenant SaaS), optional `AllowedHosts` allowlists, and a hard **`LockToLocalOnly`** kill switch that blocks all external cloud providers at both save time and runtime.

### 3. True Multimodal Vision + Pure-.NET PDF Extraction
- Add **`PdfPig` (`0.1.16`)** (pure C#, Apache 2.0, zero native dependencies, chiseled-container compatible) in `PdfTextExtractor` so digital PDFs yield clean text for both `LocalHeuristicPreVerifier` and text/local LLMs.
- Upgrade `PluggableDocumentPreVerifier` to send native multimodal payloads:
  - **`Ollama`**: `/api/chat` with native `images` base64 array + strict JSON Schema `format` enforcement.
  - **`OpenAiCompatible` / `AzureOpenAi`**: multimodal `image_url` (`data:<mime>;base64,...`) content blocks.
  - **`Gemini`**: native `inline_data` (PDFs + images).
  - **`Anthropic`**: `/v1/messages` with native `document` (`application/pdf`) and `image` base64 blocks.
- Preserve deterministic mismatch checking (`LocalHeuristicPreVerifier.ComputeMismatches`), automatic fallback to `LocalHeuristicPreVerifier` on external failure, OpenTelemetry metrics/tracing (`documenta.ai.preverifications`, `documenta.ai.preverification.duration`, `gatepass.ai.preverify`), and mandatory human four-eyes approval (`Submitter ≠ Approver`).

### 4. Opt-In Tailor-Made Docker Model Overlay (`compose.ai.yaml`)
- Ship `ai/Modelfile.documenta-ocr` (bilingual EN/ES industrial compliance extraction system prompt, `temperature = 0`, deterministic seed) built atop **`qwen2.5vl:3b`** (overridable via `AI_BASE_MODEL`, e.g., `gemma3:4b` or CPU-tiny `qwen2.5:1.5b`).
- Ship `compose.ai.yaml` (`ollama/ollama:0.6.5` on `documenta-net` + one-shot `ai-model-init` + persistent `ai_models` volume), keeping the core `documenta-web` chiseled image lightweight.

## Alternatives Considered

- **Baking an ONNX/GGUF model directly into `Documenta.Web/Dockerfile`:** Rejected because a 2.5–3 GB model would bloat web container images, slow CI/CD rollouts, and violate chiseled container minimalism. An opt-in `compose.ai.yaml` sidecar cleanly separates web scaling from model inference.
- **Storing tenant API keys in plaintext in MongoDB:** Rejected because database dumps or read-only replicas would expose customer OpenAI/Gemini/Anthropic billing keys. AES-256-GCM envelope encryption protects secrets at rest.

## Consequences

- **Positive:** Satisfies both air-gapped industrial plants (local Docker vision model + `LockToLocalOnly`) and cloud-first enterprises (per-tenant BYOAI across 5 LLM protocols) with zero vendor lock-in and full OTel observability.
- **Trade-offs:** Operators deploying in production with per-tenant cloud keys should set a dedicated `AiPreVerification__EncryptionKey` (≥ 32 bytes) in `.env` so key rotation is decoupled from JWT signing keys.
