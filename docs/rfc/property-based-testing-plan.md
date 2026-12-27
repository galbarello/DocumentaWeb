# Implementation Plan: Property-Based Testing for CQRS & Domain Invariants

## Goal Description
DocumentaWeb's core architecture is **CQRS + Event Sourcing** (`AggregateRoot`, `IEventStore`, SHA-256 hash-chained `Event` streams, read-model projectors, `ClearanceEvaluator`, `EntitlementEvaluator`, and deterministic LATAM validators). Example-based unit tests verify known happy/error paths, whereas **Property-Based Testing (PBT)** generates hundreds of randomized command sequences, edge-case inputs, and interleaved multi-tenant operations — automatically shrinking any failing case to the minimal counterexample.

This plan introduces **CsCheck** (`5.0.2`, pure C#, zero transitive dependencies) into `Documenta.Tests` to verify universal invariants across:
1. **Event-Sourced Aggregate Replay & SHA-256 Chain Integrity** (`DocumentAggregate`, `ComplianceCredentialAggregate`, `ContractorWorkerAggregate`, `EquipmentAssetAggregate`, `TenantGovernanceAggregate`)
2. **CQRS Read-Model Projection & `ProjectionEpoch` ETag Equivalence**
3. **Entitlement & Quota Safety Invariants** (`EntitlementEvaluator` + `DefaultPackageCatalog`)
4. **LATAM Tax-ID Check-Digit & `StatutoryClauseAnalyzer` Robustness** (`AR`, `CL`, `MX`, `CO`, `PE`, `BR`)

---

## User Review Required
> [!NOTE]
> **Library Choice — `CsCheck` (`5.0.2`) vs. `FsCheck.NUnit` (`3.x`):**
> This plan recommends **`CsCheck` (`5.0.2`)** because it is pure C# with **zero transitive dependencies** (no `FSharp.Core` footprint under `<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>` and NuGet Audit), runs natively inside NUnit 4.6.1 `[Test]` methods, and provides deterministic seed replay + automatic shrinking. Let me know if you prefer `FsCheck.NUnit` instead.

---

## Proposed Changes

### 1. Central Package Management
#### [MODIFY] `Directory.Packages.props`
Add `<PackageVersion Include="CsCheck" Version="5.0.2" />`.

#### [MODIFY] `Documenta.Tests/Documenta.Tests.csproj`
Add `<PackageReference Include="CsCheck" />`.

---

### 2. CQRS Event-Sourcing & Aggregate Replay Properties
#### [NEW] `Documenta.Tests/PropertyBased/CqrsAggregatePropertyTests.cs`
Tests universal CQRS/ES invariants across randomized command sequences (100+ shrunk cases per property, fixed deterministic seed for CI reproducibility):

- **Property 1 — Replay Equivalence & Version Monotonicity:**
  For any valid sequence of commands applied to `DocumentAggregate` (Create → Update → Submit → Approve/Reject → Restore) or `ComplianceCredentialAggregate` (Submit → PreVerify → Approve/Reject/Expire), reloading a fresh aggregate via `LoadsFromHistory(events)` MUST yield identical state and `Version == events.Count - 1`.
- **Property 2 — Four-Eyes Separation Invariant:**
  For any generated `(submitterActorId, reviewerActorId)` pair where `submitterActorId == reviewerActorId` (case-insensitive / whitespace variants), `ComplianceCredentialAggregate.Approve(...)` and `DocumentAggregate` approval MUST always throw `DomainError` (`four-eyes-violation`) and emit **zero** events.
- **Property 3 — SHA-256 Hash-Chain & Tamper Detection:**
  For any sequence of events appended to `InMemoryEventStore` (and `TenantGovernanceAuditRecorder`), `VerifyChain` MUST pass; mutating any single byte/field of any event at index `i` MUST fail verification at index `<= i`.
- **Property 4 — `ProjectionEpoch` Monotonicity & `CachedGatePassReadStore` Freshness:**
  For any sequence of `GatePassEvent` projections interleaved across random `tenantId`s, each tenant's `ProjectionEpoch` strictly increases on every write to that tenant, never changes on writes to other tenants, and `CachedGatePassReadStore` never returns stale counts after a write.

---

### 3. Entitlement & Clearance Invariant Properties
#### [NEW] `Documenta.Tests/PropertyBased/ClearanceAndEntitlementPropertyTests.cs`
- **Property 5 — Additive Quota & Union Feature Monotonicity (`EntitlementEvaluator`):**
  For any base plan + random subset of add-ons (`DefaultPackageCatalog.All`), resolved `EffectiveTenantEntitlements.Features` is always a superset of the base plan's features (unless explicitly in `DisabledFeatureOverrides`), and finite `QuotaLimits` never decrease when attaching add-ons.
- **Property 6 — Non-Blocking Safety Invariant:**
  Even when `PilotExpiresAtUtc` is in the past or `WhatsAppConvs` exceeds quota, gate-exit / audit-export operations are never blocked by `EntitlementEvaluator`.
- **Property 7 — Maintenance Hold & Expired Credential Dominance (`ClearanceEvaluator`):**
  For any equipment asset with an active `MaintenanceHold` or any worker with a missing/expired mandatory credential, `ClearanceEvaluator` MUST never return `Cleared`.

---

### 4. LATAM Tax-ID & Statutory Clause Fuzzing
#### [NEW] `Documenta.Tests/PropertyBased/LatamValidatorPropertyTests.cs`
- **Property 8 — Check-Digit Single-Digit Mutation Detection (`LatamTaxIdValidator`):**
  For any validly generated `AR` CUIT, `CL` RUT, `CO` NIT, `PE` RUC, or `BR` CNPJ/CPF, flipping any single digit MUST cause `LatamTaxIdValidator.Validate(...)` to return `IsValid == false`.
- **Property 9 — Formatting Idempotence:**
  Validating `result.Formatted` for any valid tax ID MUST return `IsValid == true` with the exact same `Normalized` value.
- **Property 10 — `StatutoryClauseAnalyzer` Crash-Freedom & Host-ID Soundness:**
  For arbitrary Unicode strings (including accents, newlines, control chars, partial numbers) across `["AR", "CL", "MX", "CO", "PE"]`, `StatutoryClauseAnalyzer.Analyze(...)` never throws and never reports `HostTaxIdMatched == true` when `hostTaxId` is absent from the text.

---

## Verification Plan

### Automated Tests
1. Fast inner-loop verification of all new property tests:
   ```bash
   ./scripts/checks.sh --fast PropertyBased
   ```
2. Full 4-stage pre-merge CI gate (build, all unit/bUnit/property tests, `Code Health >= 0.95`, MongoDB 8.0 integration, 12-phase E2E):
   ```bash
   ./scripts/ci-local.sh --quiet --report-github
   ```

### Manual Verification
- Confirm deterministic seed behavior by re-running `./scripts/checks.sh --fast PropertyBased` twice and verifying identical fast execution (`< 2s`).
