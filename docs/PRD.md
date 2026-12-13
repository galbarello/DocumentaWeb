# Product Requirements Document (PRD): Documenta GatePass (DocumentaWeb v2.0)

- **Document Version:** 2.0
- **Date:** 2026-12-13
- **Status:** Accepted — Reflects Phases 1–6 + OpenTelemetry/LGTM Observability (`.NET 10 LTS`, Blazor Web App, MongoDB 8.0, MinIO S3)
- **Related Docs:** [README.md](../README.md) · [DEPLOYMENT.md](../DEPLOYMENT.md) · [Architecture Decision Records](adr/README.md)

---

## 1. Executive Summary & Product Vision

**Documenta GatePass** (built on **DocumentaWeb**) is a multi-tenant, self-hostable **Contractor, Solo Worker & Equipment Site-Access Compliance Platform** powered by `.NET 10 LTS`, Event Sourcing with SHA-256 cryptographic hash chaining, MongoDB 8.0, and MinIO/S3 evidence storage.

Host companies (industrial plants, logistics hubs, utilities, construction sites) define mandatory compliance profiles per work risk and machinery class (e.g., *Work at Height Insurance*, *Automated Ladder Operational Certification*, *Company General Liability*). Contracting companies and independent solo contractors onboard via single-use invitations, upload PDF/photo evidence, pass four-eyes review, and receive compact **ES256 cryptographically signed QR badges & equipment stickers** that gate controllers scan on mobile PWA — **even when site Wi-Fi or cellular connectivity drops**.

> **Vision Statement:** Eliminate unsafe site entry and paper compliance bottlenecks with cryptographically verifiable, offline-ready worker and equipment clearance — with zero "supplier tax" and court-defensible SHA-256 audit trails.

---

## 2. Market Positioning & Competitive Comparison (2026)

| Platform | Target Market | Commercial Model | Offline ES256 Worker + Equipment QR | Self-Hosted / Air-Gap | Tamper-Evident Audit Chain |
|---|---|---|---|---|---|
| **ISNetworld / Avetta / Veriforce** | Heavy industrial & energy (Global) | Host fee + \$1k–\$10k+/yr supplier tax | Weak (office prequalification) | Cloud SaaS only | Mutable CRUD DB |
| **HammerTech / Sine (Honeywell)** | Construction & facilities (Global) | Per-project / per-site SaaS | Online worker QR check-in only | Cloud SaaS only | Mutable CRUD DB |
| **Certronic / Exactian / SICOP** | Industrial & energy (LATAM) | Per-contractor / enterprise service | Basic online badge lookup | Cloud SaaS only | Mutable CRUD DB |
| **Documenta GatePass** | **Industrial plants, logistics, construction & regulated facilities** | **Host-Pays SaaS or Self-Hosted Enterprise License (Zero Contractor Tax)** | **Native ES256 Offline Worker & Equipment QR + Live Muster** | **100% Chiseled Docker / Air-Gap Ready** | **Native SHA-256 Event Sourcing** |

---

## 3. Delivered Platform Capabilities (Phases 1–6 + Observability)

| Pillar | Delivered Capabilities | Key ADRs |
|---|---|---|
| **Core CQRS & Tamper-Evident Store** | `.NET 10 LTS`, async CQRS bus, SHA-256 per-aggregate hash chaining, `verify-chain` CLI & `/status` UI, controlled Host Safety Policies (`/host/policies`) with LCS diff & non-destructive restore | ADR-0001–0008 |
| **Multi-Tenant Identity & SSO** | PBKDF2-HMAC-SHA512, JWT Bearer + rotating refresh tokens with replay detection, persistent MongoDB user/invitation directory (`gp_users`, `gp_invitations`), single-use self-service onboarding (`/invite/{token}`, `/host/users`), ASP.NET Core OpenID Connect (Entra ID / Okta / Keycloak), 7 RBAC roles | ADR-0009, ADR-0015 |
| **Compliance Domain & Clearance** | Risk profiles, company-level insurance inheritance, Contracting Companies & Solo Contractors (`IsIndependent`), four-eyes credential approval, HostAdmin emergency waivers (`<= 72h`), private S3/MinIO SHA-256 evidence vault | ADR-0009, ADR-0010 |
| **Signed QR & Physical Gate** | Per-tenant ES256 (P-256) keys, public JWKS (`/.well-known/gate-jwks/{tid}`), `QRCoder` SVG/PNG badges & equipment stickers, `Entry`/`Exit` online scanning, **Live On-Site Muster List**, idempotent offline sync with discrepancy detection | ADR-0011 |
| **Mobile-First PWA & Localization** | Zero-CDN installable PWA, camera `BarcodeDetector` + manual fallback, browser Web Crypto ES256 offline verification, IndexedDB scan queue, 7 role-aware Blazor views, Light/Dark theme + `EN`/`ES` bilingual toggle | ADR-0012, ADR-0015 |
| **Proactive Alerts, Webhooks & Exports** | Background 30/14/7/1-day expiry alert worker (`gp_expiry_alerts`), HMAC-SHA256 signed outbound webhooks (`gp_webhooks`) + SMTP email channel, signed auditor `.zip` bundles (`manifest.sha256` + MinIO PDFs + chain proof), formula-safe CSV reports, cross-tenant penetration tests | ADR-0013, ADR-0015 |
| **Observability & Operations** | Zero-dependency domain `ActivitySource`/`Meter`, OpenTelemetry OTLP traces/metrics/JSON logs, MongoDB query spans, `X-Correlation-Id`/`X-Trace-Id`, opt-in **Grafana LGTM** stack (`compose.observability.yaml`) with pre-provisioned dashboard & Prometheus alert rules | ADR-0014 |

---

## 4. Next-Phase Roadmap (Phases 7–8)

### Phase 7 — AI Document Pre-Verification & Field Execution (`feat/ai-ocr-and-inductions`)
- **AI Document OCR Assistant:** Pluggable LLM/OCR provider extracting policy numbers, tax IDs, coverage limits, and expiry dates from uploaded PDFs/photos with confidence badges (preserving mandatory human four-eyes approval).
- **Policy Read-Acknowledgement Gating:** Link published `/host/policies` documents as mandatory clearance rules (`POLICY-ACK:{docId}`) before a worker's QR badge activates.
- **Equipment Daily Pre-Use Safety Checklists:** 30-second operator pre-shift checklist attached to equipment QR scans (auto-triggers `MaintenanceHold` on critical failure).

### Phase 8 — Hardware Access Control & SaaS Metering (`feat/hardware-integrations-and-billing`)
- **Turnstile / Barrier Relay Bridge:** Hardware profiles for Paxton, Hikvision, and ZKTeco triggered via signed gate-granted events.
- **Multi-Tenant Plan Limits & Billing:** Site/contractor quotas, retention policies, and Stripe usage metering.
