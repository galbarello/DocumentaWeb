# Documenta GatePass — Launch Readiness Checklist & Missing Phases

> **Baseline:** Synchronized through **PR #60 / ADR-0035 / Phase 13 E2E** (`256/256` unit/bUnit tests, `8` MongoDB 8.0 integration tests, `13/13` E2E phases, Code Health `0.9613 >= 0.95`).  
> **Related:** [PRD](../PRD.md) · [Deployment Runbook](../../DEPLOYMENT.md) · [Pan-LATAM Strategy](latam-expansion-plan.md) · [Compliance & Privacy Plan](../compliance/compliance-privacy-and-audit-plan.md)

---

## 1. Launch Readiness Checklist (Go / No-Go Gates)

### A. Repository & Engineering Baseline
- [x] **Core CQRS/ES, SHA-256 Hash Chains, Four-Eyes & Auth** (`ADR-0001`–`0016`, `Phase 01–04`)
- [x] **BYOAI + Local-AI-First (`Ollama`) + `$5`-Capped OpenRouter OCR** (`ADR-0017`, `0021`, `0031`, `Phase 05`)
- [x] **LATAM Wave 1 (`AR`/`CL`) & Wave 2 (`MX`/`CO`/`PE`) + Tango/Softland/SAP/TOTVS Exports** (`ADR-0020`, `0022`, `0034`, `Phase 06`, `12`)
- [x] **WhatsApp Concierge, Media Ingest & 72h Emergency Waiver Escalation** (`ADR-0023`, `0029`, `Phase 07`)
- [x] **ClamAV `INSTREAM`, Sensitive PII Link-Only Mode & Trivy/Syft SBOM/CVE Gate** (`ADR-0024`, `Phase 08`)
- [x] **Dynamic Entitlements, `/admin/plans` & 30-Day Shadow Pilot Caps** (`ADR-0030`, `0031`, `Phase 09–10`)
- [x] **Per-Tenant `ProjectionEpoch` + ETag `304` Caching & `CsCheck` Property Tests** (`ADR-0033`, `RFC-0001`, `Phase 11`)
- [x] **Consent Capture, PII Crypto-Shredding (`gp_subject_keys`) & Compliance Posture API** (`ADR-0035`, `Phase 13`, PR #60)
- [x] **GitHub `deleteBranchOnMerge: true` + Local Auto-Prune Hooks** (PR #57, PR #59)

### B. Billing, Self-Serve Onboarding & Commercial Ops
- [ ] **Self-Serve Tenant Signup (`/signup`):** Currently new tenants/pilots are provisioned via CLI/PlatformAdmin (`/admin/plans`), not a self-serve public signup flow with email verification and 30-day Shadow Pilot auto-provisioning.
- [ ] **Automated Payment & Subscription Webhooks:** Connect **Stripe** (USD/global) and/or **Mercado Pago / dLocal** (ARS/CLP/MXN/COP/PEN/BRL) webhooks to automatically upgrade, renew, downgrade, or suspend `gp_entitlements` (keeping gate-exit scans & audit `.zip` exports unblocked).
- [ ] **Automated Dunning & Pilot-Expiry Conversion Flow:** 7-day / 3-day / 0-day pre-expiry emails & in-app banner CTA to convert Shadow Pilot → Starter/Growth.

### C. External Credentials & Live Integration Verification
- [ ] **Meta WhatsApp Business Cloud API:** Verified Meta Business Manager account, production phone number, live HTTPS webhook URL, `WHATSAPP_APP_SECRET` / `VERIFY_TOKEN`, and approved Spanish/Portuguese Meta message templates (24h window & rejection/expiry alerts).
- [ ] **Live AI / OCR Keys:** Production `OpenRouter` (or tenant BYOAI `Gemini` / `OpenAI`) key configured with hard spend cap, tested with `--ai-mode live` against real blurry Argentine/Chilean PDFs/photos.
- [ ] **Transactional Email (SMTP / SES / Resend / Postmark):** Verified sending domain (`SPF`, `DKIM`, `DMARC`) for `/invite/{token}`, password resets, expiry alerts, and billing receipts.
- [ ] **Government Registry Connectors (`AR`/`CL`/`MX`/`CO`/`PE`):** Verify production API credentials/rate limits or graceful fallback behavior when `AFIP/ARCA`, `DT`, `SAT`, `DIAN`, or `SUNAT` endpoints throttle or go down.

### D. Localization Completion (i18n PR 4)
- [ ] **WhatsApp Phone-Prefix Locale Routing:** Auto-route `+54` → `es-AR`, `+56` → `es-CL` (in-session) / `es` (Meta templates), `+55` → `pt-BR`.
- [ ] **Offline PWA Locale Precaching & Localized Rule Keys:** Precache locale JSON bundles in service worker for offline garitas and localize `LatamCountryPacks` rule names/descriptions.
- [ ] **Optional Empirical Translation Bake-Off:** Run `scripts/i18n-bakeoff.py` if benchmarking `Ollama` vs `OpenRouter` quality before GA.

### E. Infrastructure, Security & Reliability Ops
- [ ] **Production Domain, DNS & TLS Reverse Proxy:** Public HTTPS termination (Caddy / Nginx / Traefik) with WebSocket upgrade support for Blazor `InteractiveServer` SignalR circuits.
- [ ] **Production Secrets Hygiene:** Rotate all `.env` defaults (MongoDB password, MinIO keys, JWT signing secret, PII vault master key, ClamAV network isolation) and store outside git.
- [ ] **MongoDB 8.0 & S3/MinIO Automated Backups + Restore Drill:** Scheduled `mongodump` + MinIO bucket replication/snapshot to off-site object storage, plus a tested restore drill.
- [ ] **Monitoring & P1 Alerting:** Deploy `compose.observability.yaml` (Grafana LGTM) with alerts on `/health/ready`, error rate, ClamAV down, and disk/memory thresholds.
- [ ] **Security Gate & Pentest:** Run `./scripts/ci-security-scan.sh --strict` with zero unmitigated `HIGH`/`CRITICAL` CVEs; schedule 3rd-party pentest if targeting Tier-1 mining/oil & gas RFPs.

### F. Legal, Marketing & Go-To-Market
- [ ] **Hosted Legal Pages:** Publish live Terms of Service and versioned Privacy Notice URLs referenced by `/invite/{token}` and WhatsApp consent capture (`PrivacyConsentRecordedEvent`).
- [ ] **Commercial Website Deployment (`site/`):** Deploy `compose.marketing.yaml` to public marketing domain with live demo booking / Shadow Pilot signup CTA and verify all 8 Google Drive marketing videos play cleanly.
- [ ] **Channel Partner Pack:** Finalize reseller/commission SLA (`30%` recurring HSE / ART broker partner model, e.g., Premedoc pilot).

---

## 2. Missing Implementation Phases (Phases 14–17)

| Phase | Target Milestone | Scope & Deliverables | E2E Gate |
|---|---|---|---|
| **Phase 14** *(Launch Blocker — Public GA)* | Self-Serve Onboarding & Automated Billing | `/signup` self-serve Shadow Pilot provisioning + email verification; Stripe + Mercado Pago / dLocal checkout & idempotent webhook handler updating `gp_entitlements`; pilot-expiry conversion alerts; live SMTP health check | `e2e/phases/phase_14_billing_onboarding.py` |
| **Phase 15** *(Launch Blocker — LATAM Concierge)* | i18n PR 4 & Live WhatsApp Routing | Phone-prefix locale routing (`+54`/`+56`/`+55`), offline PWA locale bundle precaching, localized `LatamCountryPacks` rule keys, per-locale bUnit tests, and Localization dimension in `code-health-gate.py` | `e2e/phases/phase_15_i18n_whatsapp_routing.py` |
| **Phase 16** *(Launch Blocker — Soft Launch & Prod)* | Production Hardening, TLS & Automated Backups | Production Caddy/Traefik TLS overlay (`compose.prod.yaml` update), automated `mongodump` + S3 off-site backup & restore verification script (`scripts/backup-and-verify.sh`), key-rotation runbook/CLI, and live prod smoke check | `e2e/phases/phase_16_backup_prod_hardening.py` |
| **Phase 17** *(Post-MVP / Wave 3 Enterprise)* | Brazil Scale, Tier-2 Chains & Turnstile Relays | Native Brazil `eSocial` XML (`S-2210`/`S-2220`/`S-2240`) + `FGTS`/`CND`, `ParentContractorOrgId` Tier-2 subcontractor hierarchies, and hardware turnstile edge relay bridge (ZKTeco, Hikvision, Control iD) | `e2e/phases/phase_17_brazil_tier2_turnstiles.py` |

---

## 3. Recommended Execution Order

1. **Path A — Fast Soft Launch (Design Partners / Premedoc Pilot, ~1 week):**
   - Implement **Phase 16** (TLS + automated backups + prod secrets/alerts) and **Phase 15** (i18n PR 4).
   - Provision initial pilot tenants manually via `/admin/plans` (`ShadowPilot` / `Growth`) while completing Meta WhatsApp verification, SMTP domain setup, and public `site/` deployment.
2. **Path B — Full Self-Serve Public GA (~2–3 weeks):**
   - Implement **Phase 14** (self-serve `/signup` + Stripe / Mercado Pago / dLocal billing webhooks) on top of Path A.
3. **Path C — Brazil & Tier-1 Mining Enterprise Expansion:**
   - Implement **Phase 17** + schedule 3rd-party pentest and Enterprise Source-Code Escrow.
