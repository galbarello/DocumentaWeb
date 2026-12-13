# ADR-0016: AI Document Pre-Verification, Policy Read-Acknowledgement Gating & Daily Equipment Pre-Use Checklists

- **Status:** Accepted
- **Date:** 2026-12-13
- **Deciders:** DocumentaWeb Architecture & Product Team

## Context

Following commercial readiness (ADR-0015), three high-leverage field and compliance bottlenecks remained for enterprise industrial buyers:

1. **Manual Evidence Review Bottleneck:** Host Compliance Reviewers manually transcribe policy numbers, tax IDs, and expiration dates from contractor PDFs/images, risking clerical errors while still requiring strict human four-eyes approval (`Submitter ≠ Approver`).
2. **Disconnected Safety Policies & Gate Clearance:** DocumentaWeb already manages versioned, four-eyes-approved Host Safety Policies (`DocumentAggregate`), yet updating a critical SOP (e.g., Lockout/Tagout or Hot Work) did not automatically require contractor workers to re-acknowledge the new version before entering the gate.
3. **Point-in-Time vs. Daily Equipment Safety:** Annual inspection certificates prove an aerial lift was certified months ago, but do not catch a morning hydraulic leak or broken emergency stop before the machine rolls onto the plant floor.

## Decision

We extend **Documenta GatePass** with three integrated, event-sourced capabilities:

### 1. Pluggable AI Document Pre-Verification Assistant (Advisory Only)
- Define `IDocumentPreVerifier` and `IDocumentPreVerificationStore` (`gp_preverifications` in MongoDB, `InMemoryDocumentPreVerificationStore` for in-memory mode).
- Ship a zero-dependency, 100% air-gap `LocalHeuristicPreVerifier` as the default provider (`AiPreVerification:Provider = "Local"`), extracting policy numbers, CUIT/EIN tax IDs, expiry dates, and safety keywords and flagging discrepancies against contractor-declared metadata (`LocalHeuristicPreVerifier.ComputeMismatches`).
- Support optional external LLM providers (`"Gemini"` and `"OpenAiCompatible"` for OpenAI / Azure OpenAI / local Ollama) via `PluggableDocumentPreVerifier` with automatic fallback to `LocalHeuristicPreVerifier` on network/parse failures.
- **Safety Invariant:** AI Pre-Verification is strictly advisory (`POST/GET /api/v1/tenants/{tid}/credentials/{credentialId}/preverify` + **AI Pre-Verify** button in `HostReviews.razor`). It NEVER auto-approves credentials; human four-eyes approval remains mandatory.

### 2. Policy Read-Acknowledgement Gating (`POLICY-ACK:{policyDocumentId}`)
- Append `WorkerPolicyAcknowledgedEvent` to `ContractorWorkerAggregate` via `AcknowledgeWorkerPolicyCommand` (`POST /api/v1/tenants/{tid}/workers/{workerId}/policies/{policyDocumentId}/acknowledge` and the Host Safety Policies panel in `ContractorWallet.razor`).
- Project acknowledgements onto `WorkerView.PolicyAcknowledgements` in both `InMemoryGatePassReadStore` and `MongoGatePassReadStore`.
- Inject `IDocumentReadStore?` into `ClearanceEvaluator`: any mandatory worker rule whose `RuleCode` starts with `POLICY-ACK:{docId}` checks that the worker acknowledged a version `>= latest Published DocumentView.Version`. When a Host Admin publishes a new policy revision, affected workers are **automatically denied at the gate** until they re-acknowledge the updated version (or hold a time-boxed HostAdmin emergency waiver).

### 3. Daily Equipment Pre-Use Safety Checklists with Automatic Maintenance Hold
- Append `EquipmentPreUseCheckRecordedEvent` to `EquipmentAssetAggregate` via `RecordEquipmentPreUseCheckCommand` (`POST/GET /api/v1/tenants/{tid}/equipment/{equipmentId}/preuse-checks` and inline checklist controls on `ContractorWallet.razor`).
- Project inspection history into `gp_equipment_checks` and update `EquipmentView.LastPreUseCheckUtc` / `LastPreUseCheckPassed`.
- **Critical Safety Invariant:** If any checklist item has `IsCritical == true && Passed == false`, `EquipmentAssetAggregate.RecordPreUseCheck` deterministically transitions the asset to `EquipmentStatus.MaintenanceHold`, increments `BadgeVersion` (immediately invalidating active ES256 QR stickers both online and via offline revocation sync), and dispatches an outbound alert via `INotificationDispatcher`.

## Alternatives Considered

- **Auto-approving credentials above a confidence threshold (e.g., 95%):** Rejected because compliance/regulatory audits require accountable human four-eyes sign-off (`Submitter ≠ Approver`), and LLM hallucinations could pass fraudulent insurance policies.
- **Requiring an external OCR SaaS (AWS Textract / Azure Document Intelligence):** Rejected as a hard dependency because industrial and defense-adjacent customers frequently operate air-gapped or private-VPC plants. Pluggable providers with a local air-gap default satisfy both cloud and offline deployments.
- **Storing equipment checklists outside the event store:** Rejected because daily pre-use safety failures directly mutate gate clearance (`MaintenanceHold` + `BadgeVersion` bump) and belong in the SHA-256 hash-chained audit trail.

## Consequences

- **Positive:** Reviewers spot expired or mismatched certificates in seconds; Host Safety Policy updates become enforceable gate rules automatically; critical equipment defects lock out unsafe machinery instantaneously with cryptographic audit proof.
- **Trade-offs:** `LocalHeuristicPreVerifier` inspects text/ASCII-embedded PDF streams and cannot OCR rasterized scanned JPEGs without configuring `Gemini` or an `OpenAiCompatible` vision/OCR model.
