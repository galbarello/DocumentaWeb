# DocumentaWeb — Docker Deployment Strategy

## 1. Architecture Overview

```mermaid
flowchart LR
    Client["Client (HTTPS)"] --> Proxy["Reverse Proxy / TLS Terminator\n(Caddy / Nginx / Traefik)"]
    Proxy -->|"127.0.0.1:8080"| Web["Documenta.Web\n(.NET 10 Chiseled, non-root)"]
    Web -->|"documenta-net (internal)"| Mongo["MongoDB 8.0\n(Authenticated)"]
    Mongo --- Vol[("mongo_data\nPersistent Volume")]
    Console["Documenta.Console\n(profile: tools)"] -.->|"on-demand"| Mongo
```

### Design Principles
- **Minimal, distroless, non-root containers:** Both [Documenta.Web/Dockerfile](Documenta.Web/Dockerfile) and [Documenta.Console/Dockerfile](Documenta.Console/Dockerfile) use multi-stage builds targeting `mcr.microsoft.com/dotnet/*:10.0-noble-chiseled` (UID `1654`, no shell, no package manager).
- **Zero-dependency healthchecks:** Because chiseled images omit `curl`/`wget`, `Documenta.Web` ships with a built-in `--healthcheck` CLI probe that queries `GET /health/live` over loopback and returns exit code `0`/`1`.
- **Automatic schema/index readiness:** On startup, `MongoIndexInitializer` ensures the unique `(AggregateId, Version)` index exists in MongoDB before serving writes.
- **Hardened runtime defaults:** Containers run with `read_only: true`, `no-new-privileges:true`, isolated bridge networking (`documenta-net`), and log rotation in production.
- **Note on globalization:** `10.0-noble-chiseled` runs in invariant globalization mode. If culture-specific formatting or ICU time zones are needed later, switch the final stage image to `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra`.

---

## 2. Local Development

1. Copy `.env.example` to `.env` (optional for local dev; defaults are provided in `compose.yaml`):
   ```bash
   cp .env.example .env
   ```
2. Build and start the stack (auto-merges `compose.yaml` + `compose.override.yaml`):
   ```bash
   docker compose up --build
   ```
3. Verify endpoints:
   - Service info: `curl http://localhost:8080/`
   - Liveness probe: `curl http://localhost:8080/health/live`
   - Readiness probe (pings MongoDB): `curl http://localhost:8080/health/ready`
4. Run the on-demand console tool container:
   ```bash
   docker compose --profile tools run --rm console
   ```

### Running MongoDB Integration Tests Locally

With `docker compose up -d mongo` running (`compose.override.yaml` binds MongoDB to `127.0.0.1:27017`):

```bash
# Automatic ephemeral MongoDB 8.0 container + all 8 [Category("Integration")] tests:
./scripts/ci-integration.sh

# Or against an already-running MongoDB instance:
DOCUMENTA_MONGODB_URI="mongodb://documenta:dev-only-password@127.0.0.1:27017/?authSource=admin" \
  dotnet test Documenta.Tests/Documenta.Tests.csproj --filter "Category=Integration" -- NUnit.Explicit=true
```

---

## 3. Pre-Merge CI Pipeline & Local Self-Hosted Runner

DocumentaWeb enforces a **4-stage (+ Stage 5 container SBOM/CVE scan & opt-in Stage 6 perf)** pre-merge gate (`ci/pre-merge-gate`) at **\$0 cloud CI minute spend** using identical repository scripts across local CLI execution and a containerized GitHub Actions self-hosted runner:

| Stage | Script | Verification Scope |
|---|---|---|
| **Stage 1** | `./scripts/checks.sh` | NuGet vulnerability audit, Release build (`TreatWarningsAsErrors`), 223+ unit/bUnit tests, `scripts/i18n-check.py`, Code Health Gate (`>= 0.95`), and all 11 Docker Compose overlays (incl. `compose.clamav.yaml`) |
| **Stage 2** | `./scripts/ci-integration.sh` | Ephemeral `mongo:8.0` container + all 8 `[Category("Integration")]` tests (`NUnit.Explicit=true` + zero-test guard) |
| **Stage 3** | `./scripts/ci-container-smoke.sh` | Chiseled `web` + `console` Docker builds, non-root UID check, `--healthcheck`, `/health/live`, `/health/ready`, `/_framework/blazor.web.js`, and MongoDB 8.0 + ES256 JWKS restart persistence |
| **Stage 4** | `./scripts/e2e-harness.sh` | Phase-mounted black-box E2E suite (`e2e/phases/phase_01..08_*.py`) + **OCR Fidelity & AI Automatic Checks** + 72h Emergency Waiver + Privacy Policy (`--ai-mode mock` default at `\$0`, or `--ai-mode ollama|live`) |
| **Stage 5** | `./scripts/ci-security-scan.sh --strict` | Generates CycloneDX SBOMs (`artifacts/security/sbom-*.cdx.json`) and scans chiseled `web` & `console` images for `HIGH`/`CRITICAL` CVEs via Trivy / Syft |
| **Stage 6 (Opt-In)** | `./perf/scripts/run-perf-suite.sh --quick` | Production-bounded k6 load regression gate (`scripts/perf-gate.py --mode regression`) |

### A. One-Command Local Pre-Merge Runner (Works Immediately Without `workflow` OAuth Scope)

Run before merging any PR (records `.git/ci-passed/<HEAD_SHA>` locally and posts the `ci/pre-merge-gate` Commit Status directly to GitHub so `master` branch protection unlocks):

```bash
git push -u origin <feature-branch>
./scripts/ci-local.sh --report-github
```

- Fast inner-loop (Stages 1 + 2 only, skips Docker build): `./scripts/ci-local.sh --quick`
- Include Stage 4 k6 performance regression check: `./scripts/ci-local.sh --with-perf --report-github`

### B. Containerized Local GitHub Actions Self-Hosted Runner (`compose.runner.yaml`)

To run PR checks automatically on push via a local ephemeral container:

1. Create a Fine-Grained Personal Access Token scoped **only** to `galbarello/DocumentaWeb` with repository permission **`Administration: Read and write`** (used solely to mint short-lived `--ephemeral` runner registration tokens):
   ```bash
   cp .env.runner.example .env.runner
   chmod 600 .env.runner
   # Edit .env.runner and set GH_RUNNER_PAT=github_pat_...
   ```
2. Start the isolated runner daemon:
   ```bash
   docker compose --env-file .env.runner -f compose.runner.yaml up -d --build
   ```
3. Activate the staged workflows in [docs/workflows/ci.yml](docs/workflows/ci.yml) and [docs/workflows/docker-publish.yml](docs/workflows/docker-publish.yml) once your `gh` CLI token holds the `workflow` OAuth scope:
   ```bash
   gh auth refresh -h github.com -s workflow
   ./scripts/activate-github-workflows.sh
   ```
4. *(Optional failover to GitHub-hosted cloud runners)* Set repository variable `CI_RUNNER_LABELS` to `["ubuntu-latest"]` if your local workstation is offline.

### C. Enforcing `master` Branch Protection on GitHub

Apply or verify the `master` branch protection rule requiring `ci/pre-merge-gate` to pass before merge:

```bash
./scripts/setup-branch-protection.sh
./scripts/setup-branch-protection.sh --verify
```

---

## 4. Production Deployment

### Prerequisites on Target Host
- Docker Engine + Docker Compose v2
- Reverse proxy terminating TLS (e.g., Caddy, Nginx, or Traefik) forwarding HTTPS traffic (including WebSocket upgrade headers for Blazor Interactive Server / SignalR) to `127.0.0.1:8080`
- Authenticated access to GHCR (`docker login ghcr.io`)

### Deploy / Upgrade Steps
1. Create a production `.env` file on the host (restricted with `chmod 600 .env`) setting strong credentials and an **immutable release tag** (never rely on `:latest` in production):
   ```dotenv
   IMAGE_REGISTRY=ghcr.io/galbarello
   IMAGE_TAG=v1.0.0
   WEB_PORT=8080
   MONGO_ROOT_USER=documenta_prod
   MONGO_ROOT_PASSWORD=<strong-random-secret>
   MONGO_DB_NAME=documenta
   ```
2. Pull and deploy using the production compose override (note: explicitly pass both files so `compose.override.yaml` is **not** loaded):
   ```bash
   docker compose -f compose.yaml -f compose.prod.yaml pull
   docker compose -f compose.yaml -f compose.prod.yaml up -d
   ```
3. Verify readiness:
   ```bash
   docker compose -f compose.yaml -f compose.prod.yaml ps
   curl -fsS http://127.0.0.1:8080/health/ready
   ```

### Rollback
Change `IMAGE_TAG` in `.env` back to the previous known-good tag (e.g., `sha-<prev>` or `v0.9.0`) and re-run:
```bash
docker compose -f compose.yaml -f compose.prod.yaml up -d web
```

### Backups (MongoDB Event Store)
Run periodic logical snapshots from the `mongo` container:
```bash
docker compose -f compose.yaml -f compose.prod.yaml exec -T mongo \
  mongodump --username "$MONGO_ROOT_USER" --password "$MONGO_ROOT_PASSWORD" \
  --authenticationDatabase admin --db "$MONGO_DB_NAME" --archive --gzip \
  > "backup-$(date +%Y%m%d-%H%M%S).archive.gz"
```

---

## Observability & Structured Logging (OpenTelemetry + Grafana LGTM)

DocumentaWeb is instrumented with vendor-neutral **OpenTelemetry** (traces, metrics, and structured JSON logs) and ships with an opt-in **OpenTelemetry Collector + Prometheus + Loki + Tempo + Grafana** overlay (`compose.observability.yaml`).

### Start with Full Observability Stack
```bash
# Local development + Observability
docker compose -f compose.yaml -f compose.override.yaml -f compose.observability.yaml up -d --build

# Production + Observability
docker compose -f compose.yaml -f compose.prod.yaml -f compose.observability.yaml up -d
```

### Dashboards & Endpoints (localhost-bound)
- **Grafana:** `http://127.0.0.1:3002` (override via `GRAFANA_PORT`; default dev credentials: `admin` / `documenta`; override via `GRAFANA_ADMIN_USER` / `GRAFANA_ADMIN_PASSWORD`). Includes the pre-provisioned **Documenta GatePass — Operations & Security** dashboard with Trace ↔ Log ↔ Metric drill-down.
- **Prometheus:** `http://127.0.0.1:9090` (metrics + GatePass security/latency alert rules in `observability/prometheus/alerts.yml`, plus MinIO cluster metrics).
- **Loki:** `http://127.0.0.1:3100` (structured OTLP JSON logs with `TraceId` correlation).
- **Tempo:** `http://127.0.0.1:3200` (distributed traces across ASP.NET Core, CQRS commands, `ClearanceEvaluator`, Gate Scans, and MongoDB queries).
- **External OTLP Backend:** To ship telemetry to an external APM/collector without starting local LGTM containers, simply set `OTEL_EXPORTER_OTLP_ENDPOINT` on `web`.

---

## BYOAI ("Bring Your Own AI") & Self-Hosted Docker Model (`compose.ai.yaml`)

Documenta GatePass supports **per-tenant BYOAI** (configured by `HostAdmin` at `/host/ai` or via `/api/v1/tenants/{tid}/ai/config`) as well as an opt-in **self-hosted tailor-made Docker model** (`compose.ai.yaml`) so contractor PII never leaves your plant or VPC.

### Option A — Self-Hosted Tailor-Made Docker Model (Air-Gap / Zero Data Egress)
Starts a private `ollama` container (`ai-model`) and automatically builds the specialized bilingual EN/ES **`documenta-ocr`** model from `ai/Modelfile.documenta-ocr` (default base: `qwen2.5vl:3b` for vision OCR on phone photos & certificates):

```bash
# Local development + self-hosted vision model
docker compose -f compose.yaml -f compose.override.yaml -f compose.ai.yaml up -d --build

# Low-RAM CPU-only plants (1.5B text model + PdfPig PDF extraction)
AI_BASE_MODEL=qwen2.5:1.5b docker compose -f compose.yaml -f compose.ai.yaml up -d

# Air-gap locked production (blocks all external cloud AI providers platform-wide)
AI_LOCK_TO_LOCAL_ONLY=true docker compose -f compose.yaml -f compose.prod.yaml -f compose.ai.yaml up -d
```

- **Zero-Internet Plants:** Pull and build the `ai_models` volume once in staging, export the volume archive, and mount it onto air-gapped production hosts without starting `ai-model-init`.
- **Apple Silicon / Docker Model Runner:** You can also point `/host/ai` (`OpenAiCompatible`) to a host-accelerated endpoint (e.g. `http://host.docker.internal:11434` or Docker Model Runner).

### Option B — Per-Tenant Enterprise Cloud / Private Gateway BYOAI
Host Admins can configure any of **6 providers** per tenant at **`/host/ai`**:
- `Local` (zero-dependency built-in PdfPig + regex heuristic — default & automatic fallback)
- `Ollama` (private Docker / corporate Ollama with strict JSON Schema + vision `images`)
- `OpenAiCompatible` (OpenAI, vLLM, LM Studio, corporate LLM gateway with vision `image_url`)
- `AzureOpenAi` (customer's Azure OpenAI deployment)
- `Gemini` (Google AI Studio / Vertex AI with native PDF & image `inline_data`)
- `Anthropic` (Claude Messages API with native PDF `document` & `image` blocks)

### Security Guardrails
- **Encrypted API Keys at Rest:** Tenant keys are AES-256-GCM encrypted using `AiPreVerification__EncryptionKey` (set a dedicated 32+ character key in `.env` for production) and never returned in GET responses.
- **SSRF Protection:** Cloud metadata hosts (`169.254.169.254`, `metadata.google.internal`) are always blocked; set `AiPreVerification__AllowPrivateNetworkEndpoints=false` in multi-tenant public SaaS deployments, or lock egress to specific hosts via `AiPreVerification__AllowedHosts`.
- **Four-Eyes Approval Preserved:** AI pre-verification is strictly advisory and can never auto-approve credentials.
