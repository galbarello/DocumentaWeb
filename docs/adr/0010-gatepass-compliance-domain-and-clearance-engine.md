# ADR-0010: GatePass Event-Sourced Compliance Domain, Clearance Engine, and Route Reconciliation

- **Status:** Accepted
- **Date:** 2026-12-12
- **Deciders:** DocumentaWeb Engineering

## Context

Following Phase 1 ([ADR-0009](0009-multitenant-auth-jwt-and-s3-storage.md)), **Documenta GatePass** needs a multi-tenant event-sourced compliance domain capable of governing physical site access for:

1. **Contracting Companies** (with company-level credentials such as General Liability Insurance inherited by all of their workers and equipment) and **Independent / Solo Contractors** (single-person contractors who act as both company admin and worker).
2. **Contractor Workers** (e.g., Work-at-Height insurance and certified training) and **Equipment Assets** (e.g., Automated Ladders requiring operational certification and annual load tests).
3. **Host Compliance Reviewers** enforcing four-eyes approval (`Submitter != Approver`) and **Host Administrators** granting time-boxed emergency waivers (capped at 72 hours with mandatory justification) without mutating historical events.
4. **Persona & Route Reconciliation:** Prior to GatePass, `/` hosted the generic Markdown document control workspace and external contractor accounts held legacy `Editor` roles. External contractors must never edit Host Safety Policies, and `/` should serve as the role-aware GatePass hub while preserving the controlled Markdown policy library under `/host/policies`.

## Decision

1. **Five Event-Sourced GatePass Aggregates (`Documenta.Domain/GatePass/`):**
   - `ComplianceProfileAggregate`: Defines tenant-scoped compliance profiles (`base-entry`, `work-at-height`, `automated-ladder`) and typed rules (`RuleSubjectScope`: `ContractorOrg`, `Worker`, `Equipment`), expiry requirements, and warning windows.
   - `ContractorOrgAggregate`: Represents both multi-worker contracting companies (`IsIndependent = false`) and solo contractors (`IsIndependent = true`, created together with their worker aggregate via `RegisterSoloContractorCommand`), tracking contract windows (`ContractStartUtc`..`ContractEndUtc`) and `AllowedSiteIds`.
   - `ContractorWorkerAggregate` and `EquipmentAssetAggregate`: Track profile assignments, active/suspended/revoked/quarantined statuses (auto-incrementing `BadgeVersion` on non-active transitions to support Phase 3 instant QR revocation), and `HostAdmin`-only time-boxed `TemporaryWaiver` grants (hard-capped at 72 hours).
   - `ComplianceCredentialAggregate`: Tracks submitted S3/MinIO evidence (`StorageKey`, `Sha256Hex`), four-eyes approval (`SubmittedByActorId != actor.ActorId`), rejection, and revocation.
   - All GatePass events inherit from `GatePassEvent : Event`, automatically participating in SHA-256 per-aggregate hash chaining ([ADR-0007](0007-cryptographic-event-hash-chaining.md)).

2. **Deterministic Clearance Engine (`ClearanceEvaluator`):**
   - Evaluates a worker or equipment asset at a given point in time (`asOfUtc`) and optional `siteId` against:
     1. Parent contractor organization status, contract window, and site scope (`SITE-NOT-AUTHORIZED`, `CONTRACT-EXPIRED`).
     2. Subject status (`SUBJECT-INACTIVE`).
     3. All mandatory rules from assigned profiles — resolving `ContractorOrg`-scoped rules against the parent company so company insurance uploaded once satisfies all workers and equipment.
     4. Active time-boxed waivers (marking `UsedTemporaryWaiver = true` and emitting a `ClearanceWarning`).
   - Returns a deterministic `ClearanceDecision` with `IsGranted`, `ClearanceStatus` (`Cleared`, `ExpiringSoon`, `Denied`), `ValidUntilUtc` (minimum expiry across contract window, approved credentials, and active waivers), and exact human-readable `ClearanceDeficiency` entries.

3. **Persistent & In-Memory Read Stores + REST API v1:**
   - Added `IGatePassReadStore` with `MongoGatePassReadStore` (tenant-indexed collections `gp_profiles`, `gp_contractors`, `gp_workers`, `gp_equipment`, `gp_credentials`, indexed on startup by `MongoIndexInitializer`) and `InMemoryGatePassReadStore` for local/test runs.
   - `DocumentProjectionInitializer` hydrates both `DocumentReadModelProjector` and `GatePassReadModelProjector` from the canonical `IEventStore` on startup.
   - Exposed tenant-scoped `/api/v1/tenants/{tenantId}/*` endpoints (`profiles`, `contractors`, `contractors/solo`, `workers`, `equipment`, `credentials`, `clearance`, `waivers`, `summary`) in `Documenta.Web/GatePassEndpoints.cs`, scoping contractor roles strictly to their own `ContractorOrgId` and returning JSON `403 Forbidden` on `tenant-forbidden` errors.

4. **UI Route & Role Reconciliation:**
   - Moved the controlled Markdown workspace from `/` to `/host/policies` (`HostPolicies.razor`), stamping `TenantId` onto `DocumentEvent`, `DocumentView`, and `AuditEventRecord`.
   - Replaced `/` (`Home.razor`) with the role-aware **GatePass Compliance Hub** featuring live clearance evaluation, a one-click GatePass demo dataset (`GatePassSampleSeeder`), and inline four-eyes credential review for `HostComplianceReviewer` / `HostAdmin`.
   - Downgraded `contractor1` legacy `DocumentRole` from `Editor` to `Viewer` and added `solo1` (`Carlos Mendez (Solo)`) in `AuthOptions`.

## Alternatives Considered

- **Storing compliance rules & credentials in CRUD tables instead of Event Sourcing:** Rejected because physical gate denials, insurance expirations, and emergency waivers are high-liability safety records that require immutable SHA-256 hash-chained auditability and point-in-time reconstruction.
- **Duplicating company insurance onto every worker record:** Rejected in favor of rule-scoped inheritance (`RuleSubjectScope.ContractorOrg`) inside `ClearanceEvaluator`, eliminating repetitive uploads and preventing drift when a company policy is revoked or renewed.

## Consequences

- Every compliance rule change, credential submission/approval/revocation, and emergency waiver is tamper-evident and verifiable via `Documenta.Console verify-chain` and `/status`.
- Phase 3 (ES256 signed QR badges, door scanner API, and Entry/Exit muster log) can consume `ClearanceEvaluator` and `BadgeVersion` directly without schema changes.
- Restarting containers rebuilds both document and GatePass read models cleanly from MongoDB's canonical `events` collection.
