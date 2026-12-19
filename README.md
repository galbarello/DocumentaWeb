# Documenta GatePass (DocumentaWeb)

Multi-tenant **Contractor, Solo Worker & Equipment Site-Access Compliance Platform** with offline-verifiable **ES256 signed QR badges**, **SHA-256 hash-chained Event Sourcing**, **BYOAI + zero-token statutory document pre-verification**, **WhatsApp Business conversational media intake**, and **pluricentric LATAM localization (`en`, `es`, `es-AR`, `es-CL`, `pt-BR`)** — built on **.NET 10 LTS**, **Blazor Web App**, **MongoDB 8.0**, **MinIO/S3**, and **chiseled Docker**.

> The original 2013 `.NET Framework 4.0` / MonoDevelop codebase is archived on the `net40` branch.

## Quick Start

### Run with Docker Compose (Recommended — MongoDB 8.0 + MinIO S3)
```bash
docker compose up --build
```
Open `http://localhost:8080` to use the GatePass Hub, QR Gate Scanner PWA, Contractor Wallet, Risk Profiles & LATAM Country Packs, BYOAI Settings, and Event Audit Inspector.

### Run Locally with .NET 10 SDK (In-Memory Store)
```bash
dotnet run --project Documenta.Web
```

### Run Verification & Pre-Merge CI Gates
```bash
# Fast Stage 1 gate (build, unit/bUnit coverage, Code Health >= 0.95, i18n gate, Compose configs):
./scripts/checks.sh

# Full 3-stage local pre-merge CI pipeline (Stage 1 + MongoDB 8.0 integration + chiseled container smoke):
./scripts/ci-local.sh
```

## Documentation

- **Product Requirements Document (PRD v3.0):** [docs/PRD.md](docs/PRD.md)
- **Automated Localization Pipeline Spec:** [docs/i18n/localization-pipeline.md](docs/i18n/localization-pipeline.md)
- **Pan-LATAM Market & Expansion Strategy:** [docs/strategy/latam-expansion-plan.md](docs/strategy/latam-expansion-plan.md)
- **FinOps — Cloud Spend & Solopreneur Heavy-AI Plan:** [docs/finops/cloud-cost-comparison.md](docs/finops/cloud-cost-comparison.md) · [docs/finops/solopreneur-heavy-ai-operating-plan.md](docs/finops/solopreneur-heavy-ai-operating-plan.md)
- **Commercial Website & Google Vids Marketing Process:** [site/index.html](site/index.html) (`compose.marketing.yaml`) · [docs/marketing/google-vids-process.md](docs/marketing/google-vids-process.md) · [docs/marketing/google-vids-storyboards.md](docs/marketing/google-vids-storyboards.md)
- **Architecture Decision Records (`ADR-0001`–`ADR-0028`):** [docs/adr/README.md](docs/adr/README.md)
- **Deployment, Self-Hosted Runner & Operations Runbook:** [DEPLOYMENT.md](DEPLOYMENT.md)
- **Staged GitHub Actions Workflows:** [docs/workflows/ci.yml](docs/workflows/ci.yml) · [docs/workflows/docker-publish.yml](docs/workflows/docker-publish.yml)
- **Antigravity Multi-Agent Factory Guide:** [AGENTS.md](AGENTS.md)
