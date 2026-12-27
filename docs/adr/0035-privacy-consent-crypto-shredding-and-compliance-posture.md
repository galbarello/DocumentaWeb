# ADR-0035: Privacy Consent, PII Crypto-Shredding & Compliance Posture

- **Status:** Accepted
- **Date:** 2026-12-26
- **Deciders:** DocumentaWeb Engineering & Architecture
- **Related:** [ADR-0007](0007-cryptographic-event-hash-chaining.md), [ADR-0024](0024-malware-scanning-later-phase.md), [ADR-0032](0032-pragmatic-cqrs-traceability-boundary.md)

---

## Context

Enterprise and LATAM privacy laws (*Ley 25.326*, *Ley 21.719*, *LFPDPPP*, *LGPD*) require explicit consent capture, configurable retention policies, and Right-to-Erasure (*ARCO / LGPD Art. 18*). However, deleting persisted events from `IEventStore` would break the SHA-256 hash chain (`verify-chain`).

## Decision

1. **Per-Subject AES-256-GCM Crypto-Shredding (`SubjectPiiVault`):**
   - `ISubjectPiiKeyStore` (`gp_subject_keys` / `InMemorySubjectPiiKeyStore`) stores one 256-bit DEK per `(tenantId, subjectId)`.
   - `SubjectPiiCrypto.Seal` / `TryUnseal` encrypts sensitive PII fields and returns `[REDACTED-ERASURE]` once the subject key is deleted via `POST /api/v1/tenants/{tenantId}/compliance/subjects/{subjectId}/erase`.
   - `TenantGovernanceAuditRecorder` appends `SubjectPiiErasedEvent` without modifying or deleting any historical event — keeping `verify-chain` **100% valid**.
2. **Versioned Consent & Retention Policies (`CompliancePostureEndpoints`):**
   - `POST/GET /api/v1/tenants/{tenantId}/compliance/consent` records `PrivacyConsentRecordedEvent` + `ConsentRecordView` (`gp_consent_records`).
   - `GET/PUT /api/v1/tenants/{tenantId}/compliance/retention-policy` manages `TenantRetentionPolicy` (`gp_retention_policies`) + `TenantRetentionPolicyUpdatedEvent`.
   - `GET /api/v1/tenants/{tenantId}/compliance/posture` aggregates real-time chain integrity, ClamAV status, Link-Only PII mode, consent count, and retention schedule.
3. **Procurement & Governance Docs:** Added `docs/compliance/dpa-template.md`, `subprocessors.md`, and `incident-response-72h.md`.

## Consequences

- **Positive:** Satisfies LATAM/GDPR erasure and auditability simultaneously without compromising immutable SHA-256 event chains.
- **Neutral:** Adds 3 small operational collections (`gp_subject_keys`, `gp_consent_records`, `gp_retention_policies`).
