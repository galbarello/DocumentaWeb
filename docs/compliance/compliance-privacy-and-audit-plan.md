# Implementation Plan: Regulatory, Privacy & Enterprise Compliance

## Goal Description
DocumentaWeb already has strong technical compliance foundations: SHA-256 hash-chained Event Sourcing (`ADR-0007`), four-eyes approval (`ADR-0008`), ClamAV `INSTREAM` + Sensitive PII Link-Only WhatsApp mode (`ADR-0024`), Trivy/Syft SBOM & CVE scanning, and 1-click signed Legal Audit Packs (`ADR-0031`).

To close enterprise procurement and satisfy **Argentina (*Ley 25.326*)**, **Chile (*Ley 21.719*)**, **Mexico (*LFPDPPP*)**, **Brazil (*LGPD*)**, and **ISO 27001 / SOC 2** audits without breaking immutable Event Sourcing, this plan adds **4 compliance pillars**:
1. **Explicit Consent Capture & Versioning**
2. **PII Crypto-Shredding & Automated Retention (Preserving SHA-256 Event Chains)**
3. **CISO / Auditor Compliance Posture & Control Matrix**
4. **DPA, Subprocessor Register & 72h Incident Response Runbook**

---

## User Review Required
> [!IMPORTANT]
> **Crypto-Shredding vs. Deleting Events:**
> DocumentaWeb's core invariant is that persisted events are **never mutated or deleted** (`verify-chain` must pass for court defensibility). Therefore, Right-to-Erasure (*ARCO / LGPD Art. 18*) MUST be implemented via **per-subject AES-256-GCM key deletion (crypto-shredding)** in a dedicated `gp_subject_keys` vault + S3/MinIO blob deletion, leaving the SHA-256 hash chain 100% intact.

---

## Proposed Changes

### Pillar 1 — Explicit Consent Capture (`Documenta.Domain` & `Documenta.Web`)
#### [MODIFY] `Documenta.Domain/GatePass/TenantGovernanceAudit.cs`
- Add `PrivacyConsentRecordedEvent` (`TenantId`, `SubjectScope`, `SubjectId`, `NoticeVersion`, `Channel` [`web-invite` | `whatsapp`], `ActorId`, `OccurredAtUtc`).
- Add `ConsentRecordView` projection (`gp_consent_records` / `InMemory`).

#### [MODIFY] `Documenta.Web/Auth/InvitationService.cs` & `Documenta.Web/WhatsApp/WhatsAppConversationEngine.cs`
- Require explicit consent acknowledgement (with versioned privacy notice link) during `/invite/{token}` redemption and first WhatsApp conversational intake, recording `PrivacyConsentRecordedEvent` via `TenantGovernanceAuditRecorder`.

---

### Pillar 2 — PII Crypto-Shredding & Retention Engine (`Documenta.Domain` & `Documenta.Infrastructure`)
#### [NEW] `Documenta.Domain/GatePass/SubjectPiiVault.cs`
- Define `ISubjectPiiKeyStore` (`MongoSubjectPiiKeyStore` on `gp_subject_keys` + `InMemorySubjectPiiKeyStore`) holding a per-`(tenantId, subjectId)` AES-256-GCM data encryption key (DEK).
- Sensitive PII fields (`NationalId` / `DNI` / `CPF`, personal phone, address) in new events/read models can be sealed with the subject's DEK; on erasure request (`EraseSubjectPiiCommand` → emits `SubjectPiiErasedEvent` to `TenantGovernanceAggregate`):
  1. Deletes the subject's DEK from `gp_subject_keys` (rendering historical PII ciphertext permanently unreadable).
  2. Deletes/tombstones S3/MinIO evidence blobs for that subject (after statutory retention window or legal override).
  3. Redacts read-model projections (`ContractorWorkerView` shows `[REDACTED-ERASURE]`) while keeping `verify-chain` **100% valid**.
- Add configurable `TenantRetentionPolicy` (`DefaultEvidenceRetentionDays`, `InactiveWorkerAutoShredDays`, configurable per tenant/country pack).

---

### Pillar 3 — CISO / Auditor Compliance Posture & Audit Pack Upgrade (`Documenta.Web`)
#### [NEW] `Documenta.Web/CompliancePostureEndpoints.cs`
- Add `GET /api/v1/tenants/{tenantId}/compliance/posture` (`HostAdmin` / `Auditor` / `PlatformAdmin`):
  - Aggregates real-time status of: Event Chain Integrity (`VerifyAggregatesIntegrityAsync`), ClamAV Scanner (`Enabled` vs `NoOp`), Sensitive PII Link-Only Mode, OIDC SSO enforcement, Consent Coverage %, and Retention Policy.
- Include `compliance-posture.json` inside `GET /api/v1/tenants/{tenantId}/exports/legal-audit-pack.zip` (signed in `manifest.sha256`).

---

### Pillar 4 — Governance & Enterprise Procurement Pack (`docs/compliance/`)
#### [NEW] `docs/compliance/dpa-template.md`
- Bilingual-ready Data Processing Agreement (*Contrato de Encargado de Tratamiento*) aligned with *Ley 25.326*, *Ley 21.719*, *LFPDPPP*, and *LGPD*.

#### [NEW] `docs/compliance/subprocessors.md`
- Formal Subprocessor Register (MongoDB, S3/MinIO, Meta WhatsApp Cloud API with Link-Only PII toggle, OpenRouter/BYOAI/Ollama).

#### [NEW] `docs/compliance/incident-response-72h.md`
- 72-hour breach triage, key revocation (`ES256` JWKS rotation + refresh-token family revocation), and regulatory notification runbook.

#### [NEW] `docs/adr/0035-privacy-consent-crypto-shredding-and-compliance-posture.md`
- Formal ADR recording the crypto-shredding and consent architecture.

---

## Verification Plan

### Automated Tests
1. **Property-Based & Unit Tests (`Documenta.Tests/`):**
   - `CsCheck` property test verifying that after `EraseSubjectPii` (crypto-shredding) across random event streams, `EventChainVerifier.Verify(...)` **still passes 100%** while sealed PII cannot be decrypted.
   - Consent enforcement & `GET /compliance/posture` + `legal-audit-pack.zip` tests.
2. **Phase 13 E2E (`e2e/phases/phase_13_compliance_privacy.py`):**
   - End-to-end test: invite consent capture → PII crypto-shredding → `verify-chain` passes → `compliance/posture` returns live controls.
3. **Full Pre-Merge CI Gate:**
   ```bash
   ./scripts/ci-local.sh --quiet --report-github
   ```
