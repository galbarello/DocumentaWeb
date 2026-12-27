# Architecture Decision Records (ADRs)

This directory captures the architectural and engineering decisions made while modernizing **DocumentaWeb** from its 2013 `.NET Framework 4.0` baseline into a `.NET 10 LTS` event-sourced web application with Docker deployment.

## Index

| ID | Title | Status | Date |
|---|---|---|---|
| [ADR-0001](0001-upgrade-to-dotnet-10-lts.md) | Upgrade Solution to .NET 10 LTS & Modern Build System | Accepted | 2026-12-11 |
| [ADR-0002](0002-cqrs-event-sourcing-modernization.md) | Modernize CQRS & Event Sourcing Architecture | Accepted | 2026-12-11 |
| [ADR-0003](0003-mongodb-event-store-persistence.md) | MongoDB 8.0 Event Store Persistence & Serialization | Accepted | 2026-12-11 |
| [ADR-0004](0004-docker-chiseled-deployment-strategy.md) | Chiseled Docker & Compose Deployment Strategy | Accepted | 2026-12-11 |
| [ADR-0005](0005-blazor-web-app-ui-architecture.md) | .NET 10 Blazor Web App UI & Testing Architecture | Accepted | 2026-12-11 |
| [ADR-0006](0006-antigravity-multi-agent-factory.md) | Native Antigravity Multi-Agent Factory Setup | Accepted | 2026-12-11 |
| [ADR-0007](0007-cryptographic-event-hash-chaining.md) | Cryptographic Event Hash Chaining & Integrity Verification | Accepted | 2026-12-11 |
| [ADR-0008](0008-p0-compliance-auth-diff-approval.md) | P0 Compliance Features — Actor Attribution, RBAC, Version Diff/Restore, and Four-Eyes Approval | Accepted | 2026-12-11 |
| [ADR-0009](0009-multitenant-auth-jwt-and-s3-storage.md) | Multi-Tenant AuthN/AuthZ (PBKDF2 + JWT Bearer + Refresh Rotation) & S3/MinIO Evidence Storage | Accepted | 2026-12-11 |
| [ADR-0010](0010-gatepass-compliance-domain-and-clearance-engine.md) | GatePass Event-Sourced Compliance Domain, Clearance Engine, and Route Reconciliation | Accepted | 2026-12-12 |
| [ADR-0011](0011-signed-qr-gate-api-and-muster.md) | Signed QR Gate API, Per-Tenant ES256 JWKS, Offline Sync, SHA-256 Gate Logs & On-Site Muster Projection | Accepted | 2026-12-12 |
| [ADR-0012](0012-mobile-pwa-gatepass-and-offline-verification.md) | Mobile PWA GatePass, Offline ES256 Verification & Role-Aware Blazor UIs | Accepted | 2026-12-12 |
| [ADR-0013](0013-expiry-alerts-and-security-hardening.md) | Proactive Expiry Alert Worker (30/14/7/1 Days), Security Headers, and Cross-Tenant Penetration Verification | Accepted | 2026-12-12 |
| [ADR-0014](0014-opentelemetry-and-grafana-lgtm-observability.md) | OpenTelemetry Instrumentation & Grafana LGTM Observability Stack | Accepted | 2026-12-12 |
| [ADR-0015](0015-commercial-readiness-identity-webhooks-exports-i18n.md) | Commercial Readiness — Persistent Identity/OIDC, HMAC Webhooks/SMTP, Signed Audit Bundles & Bilingual Localization | Accepted | 2026-12-13 |
| [ADR-0016](0016-ai-preverification-policy-gating-and-equipment-checklists.md) | AI Document Pre-Verification, Policy Read-Acknowledgement Gating & Daily Equipment Pre-Use Checklists | Accepted | 2026-12-13 |
| [ADR-0017](0017-byoai-multimodal-providers-and-docker-model.md) | BYOAI Multi-Provider Architecture, Encrypted Tenant Keys, Multimodal Vision & Self-Hosted Docker Model | Accepted | 2026-12-13 |
| [ADR-0018](0018-code-health-gate-and-quality-standards.md) | Deterministic Code Health Gate (≥ 0.95), Roslyn Recommended Rules & Modularity Standards | Accepted | 2026-12-13 |
| [ADR-0019](0019-performance-baseline-and-throughput-optimization.md) | Performance Baseline, Throughput/Efficiency Optimizations & Horizontal Auto-Scaling | Accepted | 2026-12-13 |
| [ADR-0020](0020-latam-country-packs-monthly-compliance-and-trilingual-i18n.md) | LATAM Country Compliance Packs, Monthly Rolling Engine, Payment-Clearance API & Trilingual i18n | Accepted | 2026-12-13 |
| [ADR-0021](0021-ai-and-factory-token-expenditure-optimization.md) | Runtime BYOAI & Multi-Agent Factory Token Expenditure Optimization (≥ 30% Target) | Accepted | 2026-12-14 |
| [ADR-0022](0022-latam-phase-l2-southern-cone-clause-registry-whatsapp.md) | LATAM L2: Statutory Clause Analyzer, Registry Connectors, WhatsApp Concierge | Accepted | 2026-12-14 |
| [ADR-0023](0023-whatsapp-media-ingest.md) | WhatsApp Media Ingest — Security Model and Conversational Submit | Accepted | 2026-12-14 |
| [ADR-0024](0024-malware-scanning-later-phase.md) | ClamAV Malware Scanning, Sensitive PII Link-Only Mode & Container SBOM/CVE Gate | Accepted | 2026-12-21 |
| [ADR-0025](0025-local-ci-runner-and-pre-merge-gate.md) | Pre-Merge CI Pipeline, Containerized Local Self-Hosted Runner & Merge Gate Enforcement | Accepted | 2026-12-14 |
| [ADR-0026](0026-localization-foundation-and-automated-pipeline.md) | Localization Foundation — JSON Catalogs, Regional Fallback Chains & Automated Pipeline | Accepted | 2026-12-15 |
| [ADR-0027](0027-phase-mounted-e2e-and-ocr-ai-fidelity-harness.md) | Phase-Mounted Black-Box E2E Functional & OCR/AI Fidelity Test Harness | Accepted | 2026-12-19 |
| [ADR-0028](0028-marketing-site-and-google-vids-process.md) | Commercial Marketing Website & Repeatable Google Vids Production Process | Accepted | 2026-12-19 |
| [ADR-0029](0029-whatsapp-emergency-waiver-escalation.md) | 1-Tap WhatsApp 72h Emergency Waiver Escalation | Accepted | 2026-12-21 |
| [ADR-0030](0030-dynamic-feature-packaging-and-entitlements.md) | Dynamic Feature Packaging & Entitlement Engine | Accepted | 2026-12-23 |
| [ADR-0031](0031-wave1-deal-closer-pack.md) | Wave 1 Deal-Closer Pack — Managed Gemini Flash OCR, Tango/Softland AP Exports & Legal Audit Pack | Accepted | 2026-12-23 |
| [ADR-0032](0032-pragmatic-cqrs-traceability-boundary.md) | Pragmatic CQRS+ES Boundary — Legal Traceability vs. Operational CRUD | Accepted | 2026-12-23 |
| [ADR-0033](0033-projection-epoch-etag-caching.md) | Phased Per-Tenant Projection Epoch & Conditional ETag Caching | Accepted | 2026-12-23 |
| [ADR-0034](0034-latam-phase-l3-mexico-colombia-peru.md) | LATAM Phase L3 — Wave 2 Expansion (Mexico, Colombia & Peru) | Accepted | 2026-12-23 |
| [ADR-0035](0035-privacy-consent-crypto-shredding-and-compliance-posture.md) | Privacy Consent, PII Crypto-Shredding & Compliance Posture | Accepted | 2026-12-26 |

## Adding a New ADR

1. Copy [0000-template.md](0000-template.md) to `NNNN-short-kebab-title.md`.
2. Fill in **Context**, **Decision**, **Alternatives Considered**, and **Consequences**.
3. Add the new record to the index table above.
