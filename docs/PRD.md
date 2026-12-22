# Product Requirements Document (PRD): Documenta GatePass (DocumentaWeb v3.0)

- **Document Version:** 3.3
- **Date:** 2026-12-21
- **Status:** Accepted — Synchronized through **PR #36 / ADR-0029** (`.NET 10 LTS`, Blazor Web App, MongoDB 8.0, MinIO S3, BYOAI, WhatsApp Media Ingestor + 1-Tap 72h Emergency Waiver Escalation, ClamAV `INSTREAM` + Sensitive PII Link-Only Mode + Container SBOM/CVE Gate, 4-Stage Local Pre-Merge CI + 8-Phase E2E Harness, Pluricentric Localization Foundation, and Commercial Website + Google Vids Pipeline)
- **Related Docs:** [README.md](../README.md) · [DEPLOYMENT.md](../DEPLOYMENT.md) · [Localization Pipeline PRD](i18n/localization-pipeline.md) · [Pan-LATAM Strategy](strategy/latam-expansion-plan.md) · [MiroFish Market Analysis](strategy/mirofish-market-analysis.md) · [Google Vids Marketing SOP](marketing/google-vids-process.md) · [Solopreneur FinOps](finops/solopreneur-heavy-ai-operating-plan.md) · [ADR Index](adr/README.md)

---

## 1. Executive Summary & Product Vision

**Documenta GatePass** (built on **DocumentaWeb**) is a multi-tenant, self-hostable **Contractor, Solo Worker & Equipment Site-Access Compliance Platform** for industrial plants, mining, oil & gas, logistics hubs, utilities, and construction sites across Latin America and global regulated facilities.

Host companies define mandatory compliance profiles per work risk, country regulation, and machinery class (e.g., *ART + Cláusula de No Repetición*, *ARCA F.931*, *Chile DT F30/F30-1*, *Work at Height Certification*, *Automated Ladder Inspection*). Contractors onboard via single-use links or **WhatsApp Business chat**, submit PDF/photo evidence via web or conversational WhatsApp upload, pass **zero-token statutory pre-checks + BYOAI multimodal pre-verification** followed by mandatory human four-eyes approval, and receive **ES256 cryptographically signed QR badges & equipment stickers** verifiable offline on any gate controller's mobile PWA.

> **Vision Statement:** Eliminate unsafe site entry, statutory joint-liability exposure (*Responsabilidad Solidaria*), and paper compliance bottlenecks with cryptographically verifiable, offline-ready worker and equipment clearance — with zero "supplier tax" and court-defensible SHA-256 audit trails.

---

## 2. Market Positioning & Competitive Comparison (2026)

| Platform | Target Market | Commercial Model | Document Intake & Review | Offline ES256 Worker + Equipment QR | Self-Hosted / Air-Gap | Tamper-Evident Audit Chain |
|---|---|---|---|---|---|---|
| **ISNetworld / Avetta / Veriforce** | Heavy industrial & energy (Global) | Host fee + \$1k–\$10k+/yr supplier tax | Manual review (3–7 days), web only | Weak (office prequalification) | Cloud SaaS only | Mutable CRUD DB |
| **HammerTech / Sine (Honeywell)** | Construction & facilities (Global) | Per-project / per-site SaaS | Web upload, manual review | Online worker QR check-in only | Cloud SaaS only | Mutable CRUD DB |
| **Exactian / Sicop / Pronexo / Bernhoeft** | Industrial & mining (LATAM) | Enterprise BPO + per-worker fees | Manual BPO analysts (2–5 days), web portal | Online badge lookup (fails offline) | Cloud SaaS only | Mutable CRUD DB |
| **Documenta GatePass** | **LATAM & global industrial, mining, energy, logistics & construction** | **Host-Pays Transparent SaaS or Self-Hosted License (Zero Supplier Tax)** | **Web + WhatsApp Media Ingestor, Zero-Token Statutory Analyzer + BYOAI OCR (`seconds`) + Four-Eyes Control** | **Native ES256 Offline Worker & Equipment QR + Live Muster** | **100% Chiseled Docker / K8s + Self-Hosted Ollama BYOAI** | **Native SHA-256 Event Sourcing + Signed `.zip` Bundles** |

---

## 3. Delivered Platform Capabilities (Through PR #36 / ADR-0029)

| Pillar | Delivered Capabilities | Key ADRs |
|---|---|---|
| **Core CQRS & Tamper-Evident Store** | `.NET 10 LTS`, async CQRS bus, SHA-256 per-aggregate hash chaining, `verify-chain` CLI & `/status` UI, controlled Host Safety Policies (`/host/policies`) with LCS diff & non-destructive restore | [ADR-0001](adr/0001-upgrade-to-dotnet-10-lts.md)–[ADR-0008](adr/0008-p0-compliance-auth-diff-approval.md) |
| **Multi-Tenant Identity & SSO** | PBKDF2-HMAC-SHA512, JWT Bearer + rotating refresh tokens with replay detection, persistent MongoDB directory (`gp_users`, `gp_invitations`), single-use onboarding (`/invite/{token}`), OpenID Connect (Entra ID / Okta / Keycloak), 7 RBAC roles | [ADR-0009](adr/0009-multitenant-auth-jwt-and-s3-storage.md), [ADR-0015](adr/0015-commercial-readiness-identity-webhooks-exports-i18n.md) |
| **Compliance Domain, Policy Gating & Equipment Checks** | Risk profiles, company-level insurance inheritance, Contracting Companies & Solo Contractors (`IsIndependent`), four-eyes approval, HostAdmin emergency waivers (`<= 72h`), policy read-acknowledgement gating (`POLICY-ACK:{docId}`), 30-second daily equipment pre-use checklists (`MaintenanceHold` auto-trigger), private S3/MinIO evidence vault | [ADR-0010](adr/0010-gatepass-compliance-domain-and-clearance-engine.md), [ADR-0016](adr/0016-ai-preverification-policy-gating-and-equipment-checklists.md) |
| **Signed QR & Physical Gate** | Per-tenant ES256 (P-256) keys, public JWKS (`/.well-known/gate-jwks/{tid}`), `QRCoder` SVG/PNG badges & equipment stickers, `Entry`/`Exit` online scanning, **Live On-Site Muster List**, idempotent offline sync with discrepancy detection | [ADR-0011](adr/0011-signed-qr-gate-api-and-muster.md) |
| **BYOAI Multimodal OCR & Token Pipeline** | Pluggable per-tenant BYOAI (`Gemini`, `OpenAI`, `Anthropic`, self-hosted `Ollama` with AES-256-GCM encrypted keys), Tier-0 zero-token digital PDF short-circuit, SHA-256 result caching, and text compaction (`75%–92%` LLM token reduction) | [ADR-0016](adr/0016-ai-preverification-policy-gating-and-equipment-checklists.md), [ADR-0017](adr/0017-byoai-multimodal-providers-and-docker-model.md), [ADR-0021](adr/0021-ai-and-factory-token-expenditure-optimization.md) |
| **LATAM Statutory Packs, Clause Analyzer & Registries** | 6 national tax-ID check-digit validators (`AR`, `CL`, `MX`, `CO`, `PE`, `BR`), 1-click Country Compliance Packs, `MonthlyRolling` compliance engine, ERP/AP Invoice Payment-Clearance API (`CLEARED` vs `HOLD`), deterministic `StatutoryClauseAnalyzer` (AR *No Repetición* + `F.931`, CL `F30`/`F30-1` *"sin multas"*, host CUIT/RUT & period match), and pluggable `IGovernmentRegistryValidator` (`AR`, `CL`) | [ADR-0020](adr/0020-latam-country-packs-monthly-compliance-and-trilingual-i18n.md), [ADR-0022](adr/0022-latam-phase-l2-southern-cone-clause-registry-whatsapp.md) |
| **WhatsApp Concierge & Conversational Media Ingestor** | HMAC-verified Meta Cloud webhook (text, media & interactive reply buttons), SSRF-hardened 2-step Graph media downloader with magic-byte sniffing & `IMalwareScanner` seam, 7-day idempotency, per-phone rate limiting, org- and worker-locked phone links, stateful 30-min conversational credential submission with 1-tap hint confirmation, **1-tap `<= 72h` Emergency Waiver escalation queue** with HostAdmin four-eyes resolution & proactive WhatsApp reply, and 24h-safe rejection templates | [ADR-0022](adr/0022-latam-phase-l2-southern-cone-clause-registry-whatsapp.md), [ADR-0023](adr/0023-whatsapp-media-ingest.md), [ADR-0024](adr/0024-malware-scanning-later-phase.md), [ADR-0029](adr/0029-whatsapp-emergency-waiver-escalation.md) |
| **Mobile PWA & Pluricentric Localization Foundation** | Zero-CDN installable PWA, Web Crypto ES256 offline verification, IndexedDB queue, embedded JSON locale catalogs (`en`, `es`, `es-AR` Rioplatense voseo, `es-CL` Chilean tuteo, `pt-BR`) with regional delta fallback chains, ICU plurals, invariant-safe per-locale date/number/currency formatting, persistent `documenta.lang` cookie picker, and deterministic `scripts/i18n-check.py` CI gate + hardcoded-literal ratchet | [ADR-0012](adr/0012-mobile-pwa-gatepass-and-offline-verification.md), [ADR-0026](adr/0026-localization-foundation-and-automated-pipeline.md) |
| **Alerts, Exports, Observability, Scale, Local CI & E2E OCR/AI Harness** | 30/14/7/1-day expiry worker, HMAC webhooks + SMTP, signed auditor `.zip` + CSV exports, OTel + Grafana LGTM stack, `1,071.9 RPS / replica` capacity + K8s HPA auto-scaling, deterministic Code Health Gate (`>= 0.95`), 4-stage local pre-merge CI (`./scripts/ci-local.sh` + `compose.runner.yaml` + `master` branch protection), and auto-discovered **Phase-Mounted E2E & OCR/AI Fidelity Harness** (`./scripts/e2e-harness.sh` across Phases 01–06 with golden binary PDF + raster PNG corpus) | [ADR-0013](adr/0013-expiry-alerts-and-security-hardening.md), [ADR-0014](adr/0014-opentelemetry-and-grafana-lgtm-observability.md), [ADR-0018](adr/0018-code-health-gate-and-quality-standards.md), [ADR-0019](adr/0019-performance-baseline-and-throughput-optimization.md), [ADR-0025](adr/0025-local-ci-runner-and-pre-merge-gate.md), [ADR-0027](adr/0027-phase-mounted-e2e-and-ocr-ai-fidelity-harness.md) |
| **Commercial Website & Google Vids Marketing Pipeline** | Zero-build static commercial website (`site/` + `compose.marketing.yaml`) with `ES-AR`/`ES-CL`/`PT-BR`/`EN` switcher, interactive ES256 QR simulator, LATAM Country Pack explorer, ROI calculator, repeatable **Google Vids** 8-video catalog (`docs/marketing/` + `scripts/sync-marketing-videos.py`), and automated headless Chrome CDP screenshot capture + Google Drive sync (`scripts/capture-and-upload-marketing.sh`) | [ADR-0028](adr/0028-marketing-site-and-google-vids-process.md) |

---

## 4. Active & Next-Phase Roadmap

### Active Milestone — 100% Automated Localization Pipeline (PRs 2–4, [docs/i18n/localization-pipeline.md](i18n/localization-pipeline.md))
- **PR 1 (`MERGED — PR #27/#28`):** JSON catalogs, `es-AR` / `es-CL` fallback chains, ICU plurals, explicit locale formatting, cookie/Accept-Language resolution, 5-locale UI picker, `scripts/i18n-check.py` ratchet, and FinOps OpEx line.
- **PR 2 (`DELIVERED`):** Extracted all 551 hardcoded Razor UI literals across 21 `.razor` files into `locales/en.json` with 100% `es` & `pt-BR` coverage (`581` keys), added `DomainErrorLocalizer` (`error.<code>` via `Accept-Language` / cookie), and drove `hardcoded-baseline.json` to **`0`**.
- **PR 3:** Automated LLM translation & cross-model judge engine (`scripts/i18n-sync.py`), glossary, dialect style guides (`es-AR` voseo, `es-CL` written tuteo, `pt-BR`), translation memory, and empirical engine bake-off (`scripts/i18n-bakeoff.py`: Gemini vs Qwen-MT vs Qwen3 vs GPT/Claude judge), opening **separate review PRs** for catalog updates.
- **PR 4:** WhatsApp phone-prefix locale routing (`+54` → `es-AR`, `+56` → `es-CL` in-session / `es` Meta templates, `+55` → `pt-BR`), offline PWA locale bundle precaching, localized `LatamCountryPacks` rule keys, per-locale bUnit render tests, and a dedicated Localization dimension in `scripts/code-health-gate.py`.

### MiroFish-Validated P0/P1 Commercial & Security Hardening ([docs/strategy/mirofish-market-analysis.md](strategy/mirofish-market-analysis.md))
- **1-Tap WhatsApp 72h Emergency Waiver Escalation (P0 — `DELIVERED — ADR-0029`):** Prevents 06:00 AM gate-line deadlocks on blurry/borderline OCR rejections via 1-tap Meta interactive reply buttons, audited `gp_waiver_requests` queue, HostAdmin-only approval on `/host/reviews` & REST API, and Phase 07 E2E coverage.
- **ClamAV (`ADR-0024`) + Sensitive PII Link-Only WhatsApp Mode + Container SBOM/CVE Scan (P1 — `DELIVERED — ADR-0024`):** Streams all inbound Web/API & WhatsApp evidence through fail-closed ClamAV TCP `INSTREAM` (`compose.clamav.yaml`), enforces per-tenant Sensitive PII Link-Only / Air-Gap WhatsApp rules (`GET/PUT /privacy-policy`, keeping `EMO`/payrolls off Meta US servers under *Ley 25.326* / *Ley 21.719* / `LGPD`), attaches Trivy/Syft CycloneDX SBOM & CVE scans (`scripts/ci-security-scan.sh`), and verifies via Phase 08 E2E.
- **GTM & Pricing Discipline (Validated via Round 6 What-If):** **No permanent `\$0` Freemium** (protects `\$552/mo` solopreneur OpEx); launch with **Gated 30-Day Shadow-Mode Pilot** (`<= 25` contractors), **Zero-Config Managed OCR default on Growth (`\$499/mo`)**, **Enterprise Source-Code Escrow**, and the **30% recurring HSE & ART Broker Partner SLA Program**.

### LATAM Phase L3 — Wave 2 Expansion: Mexico, Colombia & Peru
- **Statutory Clause Analyzers & Registry Connectors:** Mexico (`REPSE`, `Opinión 32-D`, `IMSS/SUA`, `DC-3`), Colombia (`PILA`, `ARL`, `Alturas Res. 4272/2021`), and Peru (`SCTR`, `T-Registro/PLAME`, `EMO`), plus pre-built **Tango / Softland CSV & SAP/TOTVS REST** AP payment-clearance templates and local-currency official-FX invoicing.

### LATAM Phase L4 — Wave 3 Brazil Scale, Hardware Relays & Billing
- **Brazil Enterprise Depth:** Native `eSocial` XML (`S-2210`/`S-2220`/`S-2240`), `FGTS Digital`/`CND`, `NR-10/12/33/35`, `LGPD` consent & PII crypto-shredding, and `sa-east-1` overlays.
- **Field Kits, Tier-2 Chains & Turnstile Relays:** `"Garita-in-a-Box"` (`\$150` rugged PWA scanner kit), Tier-2 subcontractor chains (`ParentContractorOrgId`), edge relay bridge (ZKTeco, Hikvision, Control iD, Paxton), and tenant plan quotas + Stripe / dLocal / Mercado Pago billing rails.
