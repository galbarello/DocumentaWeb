# ADR-0032: Pragmatic CQRS+ES Boundary — Legal Traceability vs. Operational CRUD

- **Status:** Accepted
- **Date:** 2026-12-23
- **Deciders:** DocumentaWeb Engineering & Product Strategy
- **Related:** [ADR-0001](0001-upgrade-to-dotnet-10-lts.md), [ADR-0024](0024-malware-scanning-later-phase.md), [ADR-0029](0029-whatsapp-emergency-waiver-escalation.md), [ADR-0030](0030-dynamic-feature-packaging-and-entitlements.md)

---

## Context

An architectural audit across `Documenta.Domain` and `Documenta.Web` confirmed that all 7 core compliance & gate aggregates (`DocumentAggregate`, `ComplianceProfileAggregate`, `ContractorOrgAggregate`, `ContractorWorkerAggregate`, `EquipmentAssetAggregate`, `ComplianceCredentialAggregate`, `GateCheckAggregate`) use full CQRS + SHA-256 hash-chained Event Sourcing (`IEventStore`), while operational, commercial, and ephemeral collections use direct MongoDB/InMemory CRUD stores.

We want **zero traceability drift** on legal/regulatory/CISO decisions without over-architecting fast-moving commercial packaging or high-churn operational state.

## Decision

We establish a clear two-zone persistence boundary:

1. **CQRS + SHA-256 Event Sourcing Required (Legal, Compliance & CISO Traceability):**
   - Core domain aggregates (`Documents`, `Profiles`, `Contractors`, `Workers`, `Equipment`, `Credentials`, `GateChecks`, `PreUseChecklists`, `TemporaryWaivers`).
   - Governance audit events (`TenantGovernanceAuditRecorder` → `TenantGovernanceAggregate`) recording immutable SHA-256 events for:
     - `EmergencyWaiverRequestedEvent` and `EmergencyWaiverDeniedEvent` (complementing `WorkerWaiverGrantedEvent` / `EquipmentWaiverGrantedEvent`),
     - `TenantPrivacyPolicyUpdatedEvent` (*Ley 25.326* / *Ley 21.719* / `LGPD` PII Link-Only & Air-Gap toggles).
2. **Pragmatic Direct CRUD / Atomic Stores Allowed (Time-to-Market & High-Churn Ops):**
   - Commercial packaging & metering (`gp_package_catalog`, `gp_entitlements`, `gp_usage_monthly`),
   - AI provider config & cache (`gp_ai_configs`, `gp_preverifications`),
   - Webhooks & delivery logs (`gp_webhooks`, `gp_webhook_deliveries`),
   - Identity & cryptographic keys (`gp_users`, `gp_invitations`, `gp_signing_keys`, `RefreshTokenStore` — secrets must never enter replayable events),
   - Ephemeral WhatsApp state (`gp_whatsapp_sessions`, `gp_whatsapp_seen`, `gp_whatsapp_contacts`).

## Consequences

- **Positive:** 100% of court-defensible & CISO-audited decisions appear in `IEventStore`, `/status` `verify-chain`, and `legal-audit-pack.zip`, while commercial packaging (`ADR-0030`) stays agile for rapid market iteration.
