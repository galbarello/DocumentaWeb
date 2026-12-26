# Documenta GatePass (DocumentaWeb)

Multi-tenant **Contractor, Solo Worker & Equipment Site-Access Compliance Platform** with offline-verifiable **ES256 signed QR badges**, **SHA-256 hash-chained Event Sourcing**, **BYOAI + zero-token statutory document pre-verification**, **WhatsApp Business conversational media intake + 1-tap `<= 72h` emergency waiver escalation**, **ClamAV malware scanning + Sensitive PII Link-Only mode**, and **pluricentric LATAM localization (`en`, `es`, `es-AR`, `es-CL`, `pt-BR`)** — built on **.NET 10 LTS**, **Blazor Web App**, **MongoDB 8.0**, **MinIO/S3**, and **chiseled Docker**.

> The original 2013 `.NET Framework 4.0` / MonoDevelop codebase is archived on the `net40` branch.

---

## Quick Start

### 1. Run with Docker Compose (Recommended — MongoDB 8.0 + MinIO S3)
```bash
docker compose up --build
```
Open `http://localhost:8080` to use the GatePass Hub, QR Gate Scanner PWA, Contractor Wallet, Risk Profiles & LATAM Country Packs, BYOAI Settings, and Event Audit Inspector.

### 2. Run Locally with .NET 10 SDK (In-Memory Store)
```bash
dotnet run --project Documenta.Web
```

### 3. Run Verification, E2E OCR/AI Fidelity & Pre-Merge CI Gates
```bash
# Fast Stage 1 gate (build, unit/bUnit coverage, Code Health >= 0.95, i18n gate, Compose configs):
./scripts/checks.sh

# Phase-mounted E2E functional & OCR/AI fidelity harness (default $0 mock vision sidecar; or --ai-mode ollama|live):
./scripts/e2e-harness.sh

# Full 4-stage local pre-merge CI pipeline (Stage 1 + MongoDB 8.0 integration + chiseled smoke + 12-phase E2E OCR/AI):
./scripts/ci-local.sh --report-github

# Optional Stage 5 CISO container CycloneDX SBOM & CVE scan (Trivy / Syft):
./scripts/ci-security-scan.sh --strict

# Optional ClamAV fail-closed inbound evidence scanning overlay (ADR-0024):
docker compose -f compose.yaml -f compose.clamav.yaml up -d
```

---

## Marketing Website, Automated Screenshots & Google Vids

### Preview or Deploy the Commercial Website (`site/`)
```bash
docker compose -f compose.marketing.yaml up -d
```
Open `http://127.0.0.1:8095` to preview the multi-locale (`ES-AR` / `ES-CL` / `PT-BR` / `EN`) commercial site with the interactive QR Gate Scanner simulator, LATAM Country Pack explorer, ROI calculator, and Google Vids gallery. For production hosting at `$0/mo`, deploy the `site/` folder directly to **Cloudflare Pages** or **GitHub Pages**.

### Capture Automated Product Screenshots & Upload to Google Drive
All 11 Dark Mode `1920×1080` desktop and `390×844` mobile shots for `VID-01`–`VID-08` are declared in [docs/marketing/screenshot-manifest.json](docs/marketing/screenshot-manifest.json):

```bash
# 1. Boot ephemeral stack, seed realistic AR/CL GatePass data, sign in as admin, and capture PNGs via headless Chrome CDP:
./scripts/capture-and-upload-marketing.sh --no-build
# Optional filters: --locale es-CL|pt-BR|en  --theme light|dark  --video VID-06

# 2. Idempotently upload new PNGs (or update existing ones in-place) into Google Drive Assets/VID-01..VID-08:
python3 scripts/capture-marketing-screenshots.py --upload-only

# 3. Sync individual per-video Google Docs (VID-01..VID-08 - Storyboard & Script) into each Drive folder:
python3 scripts/sync-gdrive-storyboards.py
```
*(Pass `--skip-existing` to resume screenshot uploads, or `--video VID-01` / `--dry-run` on either script to target one video.)*

### Produce & Publish Feature Videos with Google Vids
1. Open **Google Vids** (`vids.new`), keep **`Horizontal`** (`16:9`) selected, and click **`Documentos...`** (or **`Crear vídeos...`** to start from a prompt + images).
2. Select the individual **`VID-XX - Storyboard & Script`** Google Doc inside `Documenta GatePass Marketing / Assets / VID-XX/`.
3. Swap in the captured PNGs from the same `Assets/VID-XX/` folder and visuals from `Brand Assets/` (`hero-gatepass.jpg`, `workflow-ai-whatsapp.jpg`), enable captions, and export/publish.
4. Add the published `embedUrl` and set `"status": "published"` in [docs/marketing/video-catalog.json](docs/marketing/video-catalog.json), then sync the website gallery:
   ```bash
   python3 scripts/sync-marketing-videos.py
   ```
See [docs/marketing/google-vids-process.md](docs/marketing/google-vids-process.md) for the complete 6-step SOP and brand kit.

---

## Documentation

- **Product Requirements Document (PRD v3.5):** [docs/PRD.md](docs/PRD.md)
- **Dynamic Feature Packaging & Entitlements Guide:** [docs/architecture/entitlements-and-packaging.md](docs/architecture/entitlements-and-packaging.md) (`/admin/plans` UI)
- **Mobile PWA Field Install Guide:** [docs/guides/mobile-install-guide.md](docs/guides/mobile-install-guide.md) (`?kiosk=1` Garita mode)
- **Automated Localization Pipeline Spec:** [docs/i18n/localization-pipeline.md](docs/i18n/localization-pipeline.md) · [Local-AI & OpenRouter Plan](docs/i18n/local-ai-localization-and-openrouter-plan.md) (`scripts/i18n-sync.py`)
- **Pan-LATAM Market Strategy & MiroFish Swarm Analysis:** [docs/strategy/latam-expansion-plan.md](docs/strategy/latam-expansion-plan.md) · [docs/strategy/mirofish-market-analysis.md](docs/strategy/mirofish-market-analysis.md)
- **FinOps — Cloud Spend & Solopreneur Heavy-AI Plan:** [docs/finops/cloud-cost-comparison.md](docs/finops/cloud-cost-comparison.md) · [docs/finops/solopreneur-heavy-ai-operating-plan.md](docs/finops/solopreneur-heavy-ai-operating-plan.md)
- **Commercial Website & Google Vids Marketing Process:** [site/index.html](site/index.html) (`compose.marketing.yaml`) · [docs/marketing/google-vids-process.md](docs/marketing/google-vids-process.md) · [docs/marketing/google-vids-storyboards.md](docs/marketing/google-vids-storyboards.md) · [docs/marketing/screenshot-manifest.json](docs/marketing/screenshot-manifest.json)
- **Architecture Decision Records (`ADR-0001`–`ADR-0034`) & RFCs (`RFC-0001`):** [docs/adr/README.md](docs/adr/README.md) · [docs/rfc/README.md](docs/rfc/README.md)
- **Deployment, Self-Hosted Runner & Operations Runbook:** [DEPLOYMENT.md](DEPLOYMENT.md)
- **Staged GitHub Actions Workflows:** [docs/workflows/ci.yml](docs/workflows/ci.yml) · [docs/workflows/docker-publish.yml](docs/workflows/docker-publish.yml)
- **Antigravity Multi-Agent Factory Guide:** [AGENTS.md](AGENTS.md)
