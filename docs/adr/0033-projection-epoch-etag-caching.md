# ADR-0033: Phased Per-Tenant Projection Epoch & Conditional ETag Caching

- **Status:** Accepted (Phase 1 Implemented; Phase 2 Queued)
- **Date:** 2026-12-23
- **Deciders:** DocumentaWeb Engineering & Architecture
- **Related:** [ADR-0012](0012-mobile-pwa-gatepass-and-offline-verification.md), [ADR-0019](0019-performance-baseline-and-throughput-optimization.md), [ADR-0032](0032-pragmatic-cqrs-traceability-boundary.md)

---

## Context

While DocumentaWeb already sustains `1,071.9 RPS / replica` (`ADR-0019`), remote gate PWAs on flaky 3G/4G networks and ERP/AP pollers (`Tango`/`Softland`/`SAP`) repeatedly poll read projections (`/summary`, `/profiles`, `/contractors`, `/workers`, `/equipment`, `/payment-clearance`). Hashing a JSON response *after* querying MongoDB saves network bandwidth but saves **zero** database or CPU work.

## Decision

We adopt a **two-phase caching architecture** driven by a lightweight per-tenant monotonic `ProjectionEpoch`:

### Phase 1 — Per-Tenant `ProjectionEpoch` + Conditional HTTP `ETag` (`304 Not Modified`) *(Implemented)*
1. **`IProjectionEpochStore` (`gp_tenant_epochs` / `InMemoryProjectionEpochStore`):**
   - Stores a monotonic `long Epoch` per normalized `TenantId` (plus an in-process 1-read fast path).
   - `GatePassReadModelProjector` atomically increments the tenant's epoch whenever any `GatePassEvent` is projected.
2. **Pre-Query `304 Not Modified` Short-Circuit (`ProjectionETagHelper`):**
   - After `TenantAuthorizationGuard.EnsureTenantAccess(...)`, hot `GET` endpoints compare the request's `If-None-Match` header against `W/"<tenant>-<epoch>"` (incorporating any query-parameter discriminator like `period` or `contractorOrgId`).
   - On match, the endpoint immediately returns **`304 Not Modified`** with `ETag` and `Cache-Control: private, no-cache` — skipping MongoDB collection scans, `ClearanceEvaluator` loops, and JSON serialization.
   - Multi-tenant safety: `Cache-Control: private, no-cache` ensures shared proxies/CDNs never cache tenant responses across tenants.

### Phase 2 — In-Process `IMemoryCache` Read-Store Decorator + 3G Polling Benchmark *(Queued)*
- Wrap `IGatePassReadStore` hot read methods (`GetProfilesAsync`, `GetSummaryAsync`) in an `IMemoryCache` decorator keyed by `(tenantId, ProjectionEpoch)` so Blazor `InteractiveServer` pages and `WhatsAppConversationEngine` also avoid redundant MongoDB roundtrips.
- Add a `k6` conditional-`ETag` polling scenario to `perf/` comparing `200` vs. `304` throughput and MongoDB opcounters.

## Consequences

- **Positive:** Eliminates redundant JSON payloads on flaky 3G gate PWAs and skips MongoDB projection queries on unchanged ERP/UI polls while preserving strict per-tenant isolation and immediate read-after-write freshness.
- **Neutral:** Adds one tiny MongoDB collection (`gp_tenant_epochs`, 1 document per tenant).
