# RFC-0001: Adopting Property-Based Testing (`CsCheck`) for CQRS & Domain Invariants

- **Status:** Accepted
- **Date:** 2026-12-23
- **Authors:** DocumentaWeb Engineering
- **Related PR:** PR #49 (`feat/property-based-testing-and-cleanup`)

---

## 1. Summary

DocumentaWeb adopts **Property-Based Testing (PBT)** using **`CsCheck` (`5.0.2`)** alongside NUnit 4.6.1 and bUnit to verify universal invariants across CQRS aggregates, SHA-256 event hash chains, per-tenant read-model projections, entitlement resolution, gate clearance, and LATAM statutory/tax-ID validators. As part of this transition, legacy 2013 `.NET Framework 4.0` BDD spec scaffolding (`ApplicationServiceSpecTests`, `BaseTesting`, and 5 unused helper files) and dead domain/web records were retired.

---

## 2. Motivation: Why We Changed from Legacy Spec Scaffolding to Property-Based Testing

1. **CQRS + Event Sourcing Is Naturally Algebraic:**
   Every `AggregateRoot` (`DocumentAggregate`, `ComplianceCredentialAggregate`, `ContractorWorkerAggregate`, `EquipmentAssetAggregate`, `TenantGovernanceAggregate`) is a pure state machine `(State, Command) -> Events` paired with `LoadsFromHistory(Events) -> State`. Example-based tests only check 1–2 hand-picked sequences; PBT exercises hundreds of randomized command sequences and interleaved tenant operations.
2. **Retiring Low-Signal Legacy Scaffolding:**
   The archived `BaseTesting` / `ApplicationServiceSpec` harness from the 2013 `net40` era only tested a synthetic `RenameCommand` rather than real domain invariants. Replacing it with `CsCheck` eliminates ~400 lines of dead test plumbing while dramatically increasing invariant coverage.
3. **Zero Transitive Dependency Overhead:**
   `CsCheck` (`5.0.2`) is pure C# with zero external dependencies (unlike `FsCheck.NUnit`, which pulls in `FSharp.Core`), keeping `<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>` and NuGet Audit (`NU190x`) clean.

---

## 3. Concrete Benefits for DocumentaWeb

| Area | Property Verified | Concrete Benefit for the App |
|---|---|---|
| **Aggregate Replay & Versioning** | `LoadsFromHistory(events)` reproduces exact state and `Version == events.Count - 1` across random edit/submit/approve sequences | Prevents subtle event-sourcing replay drift and optimistic concurrency mismatches (`ADR-0001`–`ADR-0008`). |
| **Four-Eyes Separation** | Self-approval (including case-insensitive actor IDs) always throws `DomainError("four-eyes-violation")` with 0 emitted events | Guarantees court-defensible compliance segregation of duties across both Document SOPs and GatePass credentials. |
| **SHA-256 Hash-Chain Integrity** | `EventChainVerifier.Verify` passes on arbitrary-length chains and fails whenever any single event hash is mutated | Proves tamper-evidence across arbitrary stream lengths rather than fixed-size fixtures. |
| **Multi-Tenant ETag & Cache Freshness** | Interleaved `tenant-a` / `tenant-b` projections strictly increment only the target tenant's `ProjectionEpoch` and invalidate `CachedGatePassReadStore` | Eliminates cross-tenant cache bleed and stale read-after-write bugs (`ADR-0033`). |
| **Entitlements & Core Safety** | Random base plan + add-on subsets monotonically expand features/quotas; expired pilots/quotas never disable `CoreGatePassQr` or `TierZeroStatutoryOcr` | Guarantees packaging changes (`ADR-0030`) can never lock workers inside a site or block audit exports. |
| **LATAM Validators & Clause Fuzzing** | Single-digit mutations on generated `AR` CUIT / `CL` RUT always fail; `StatutoryClauseAnalyzer` never crashes on arbitrary Unicode | Hardens zero-token OCR/WhatsApp pipelines against malformed PDF text and OCR typos (`ADR-0022`, `ADR-0034`). |
| **Automatic Shrinking & Fast CI** | Failing inputs shrink to minimal counterexamples; all 9 suites (~900+ iterations) execute in `< 100 ms` | Gives developers high-signal counterexamples without slowing down `./scripts/checks.sh --fast`. |

---

## 4. Adoption Guidelines

1. **Keep PBT suites under `Documenta.Tests/PropertyBased/`** so developers can run them in `< 1s` via `./scripts/checks.sh --fast PropertyBased`.
2. **Test universal invariants, not implementation details:** Focus on replay equivalence, monotonicity, idempotence, round-tripping, authorization invariants, and fuzzing untrusted text parsers.
3. **Avoid external I/O inside `Gen.*.Sample(...)`:** Run generators against in-memory aggregates, `InMemoryEventStore`, `InMemoryGatePassReadStore`, and pure domain evaluators; keep MongoDB/Docker checks in `[Category("Integration")]` and `e2e/phases/`.
