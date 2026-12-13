# ADR-0019: Performance Baseline, Throughput/Efficiency Optimizations & Horizontal Auto-Scaling

- **Status:** Accepted
- **Date:** 2026-12-13
- **Deciders:** DocumentaWeb Engineering

## Context

Following the Code Quality Sprint (ADR-0018), DocumentaWeb had strong static hygiene (`0.9920 >= 0.95`) and full feature parity across GatePass Phases 1–7 and BYOAI, but had no empirical capacity baseline or automated performance regression gate.

In **Phase 1 (PR #17)**, we introduced a production-bounded stress testing harness (`compose.perf.yaml`, matching `compose.prod.yaml` limits: `web` 1.0 CPU / 512 MB, `mongo` 1.0 CPU / 1 GB, `minio` 1.0 CPU / 512 MB), 6 containerized `grafana/k6` scenarios, 1 Hz container & MongoDB opcounter telemetry, and `scripts/perf-gate.py`. That baseline revealed five primary bottlenecks:

1. **O(N) Event Replay & Per-Site Write Serialization:** `GateCheckCommandHandlers` acquired one `SemaphoreSlim` per site and replayed the entire site gate history from MongoDB on every scan (`80.18 scans/s`, `3.33s` P95, `14.78` MongoDB ops/scan).
2. **Full-Store SHA-256 Verification & Unbounded `.ToListAsync()`:** `GET /gate/logs` loaded `limit: int.MaxValue` logs and called `IEventStore.VerifyIntegrityAsync()`, reading every event in MongoDB into managed heap RAM on every request (`896 ms` P95, spiking Web RSS to `486 MB / 512 MB`).
3. **Blazor `/` SSR N+1 Query Storm:** `Home.razor.cs` called `ClearanceEvaluator.EvaluateWorkerAsync`/`EvaluateEquipmentAsync` in a serial loop over all 156 subjects (~636 MongoDB queries per SSR request: `40.7 req/s`, `11.5s` P95, `130.24` MongoDB ops/req).
4. **Serial Read Fan-Out & Full-Org Credential Over-Fetching:** `ClearanceEvaluator` sequentially fetched worker (twice), org, all profiles, and all credentials for the entire contractor organization without a `(TenantId, ContractorOrgId)` index.
5. **Sync-over-Async Auth & Per-Request Overhead:** `UserDirectory` blocked ThreadPool threads via `.GetAwaiter().GetResult()`, `JwtTokenService` allocated `new JwtSecurityTokenHandler()` per token, and `ObservabilityExtensions` resolved loggers and allocated `Dictionary` scopes per request.

## Decision

We executed **Phase 2 (PR #18)** strictly in priority order (**P0 Throughput & Concurrency → P1 Resource Efficiency → Horizontal Auto-Scaling**), enforcing ≥ +20% improvement across all P0/P1 metrics via `scripts/perf-gate.py --mode target-20`:

### P0 — Throughput & Concurrent Users
- **Per-Gate Sharded O(1) Write Path:** Added `GateCheckAggregate.GetGateStreamId(tenantId, siteId, gateId)` to remove cross-gate write contention at the same site, paired with a bounded `GateCheckCommandHandlers` stream-state cache (`Version` + 2,048 recent `ScanId` ring buffer). On `ConcurrencyException` (e.g., cross-replica write), the cache evicts and reloads transparently from `IEventStore`.
- **O(1)-Memory Streaming Hash-Chain Verification & Batched Tail Check:** Introduced `EventChainStreamVerifier` and `MongoStore.VerifyAggregatesIntegrityAsync` (in `MongoStore.Integrity.cs`) using cursor streaming (`BatchSize = 500`), single-flight per-aggregate locks, `O(1)` write-tip watermark advancement on `SaveEventsAsync`, and a single batched `$or` MongoDB query across all cached aggregates on `GET /gate/logs`. Explicit `VerifyIntegrityAsync()` / `console verify-chain` remains 100% uncached full-store streaming verification.
- **Indexed Subject-Only Credential Queries & Parallel Reads:** Added `IGatePassReadStore.GetCredentialsForSubjectAsync` hitting `ix_gp_credentials_tenant_subject_rule`, compound indexes `ix_gp_credentials_tenant_org_status` and `ix_gp_gate_logs_tenant_time`, parallel `Task.WhenAll` reads in `ClearanceEvaluator`/`GetSummaryAsync`/`GetRevocationsAsync`, and parallel atomic `UpdateOneAsync(upsert)` projections in `MongoGatePassReadStore.Projections.cs`.
- **Short-TTL Multi-Replica-Safe Caches:** Added event-invalidated short-TTL read-through caches for tenant profiles (5s), contractor orgs (5s), tenant summaries (3s), ES256 signing keys (15s), and pre-decoded `ECParameters` in `GateQrTokenService`.
- **Batched Blazor SSR Evaluation & True Async Auth:** Added `ClearanceEvaluator.EvaluateBatchAsync` (reducing `/` SSR from ~636 queries to 6 parallel queries), converted `UserDirectory`/`JwtTokenService`/auth endpoints to true `async`/`await` with singleton `JsonWebTokenHandler`, and added ETag (`304 Not Modified`) on `/gate/revocations` + `Cache-Control` on JWKS.

### P1 — Resource Efficiency
- Cached `ILogger` outside the request delegate and switched HTTP access logging to `[LoggerMessage]` source-generated methods with configurable `Observability:TraceSampleRatio` (`0.2` in prod/perf).
- Enabled Brotli + Gzip `Fastest` response compression, tuned `MongoClientSettings` pool (`Min=8`, `Max=150`), added `EventTypeCache` & `InsertOneAsync` fast path in `MongoStore`, bounded Blazor Server `CircuitOptions`, and configured `DOTNET_GCServer=1` + `DOTNET_GCHeapHardLimitPercent=75`.

### Horizontal Auto-Scaling & Multi-Replica Readiness
- Added `IDistributedLeaseProvider` (`MongoDistributedLeaseProvider` using atomic conditional upserts in `gp_leases`, plus `InMemoryDistributedLeaseProvider`) so `ExpiryAlertBackgroundService` runs single-leader expiry sweeps across `N` replicas without duplicate alerts.
- Added `compose.scale.yaml` + `deploy/nginx/nginx.conf` (`least_conn` for `/api/*`, `ip_hash` + WebSocket upgrade for Blazor SignalR) for multi-replica Docker Compose deployments.
- Added production Kubernetes auto-scaling manifests under `deploy/k8s/` (`Deployment`, `Service`, `HorizontalPodAutoscaler` `autoscaling/v2` scaling `2 → 10` pods on 65% CPU / 75% memory, and `PodDisruptionBudget`).

## Verified Results (Single Instance, `1.0 CPU / 512 MB` `web` + `1.0 CPU / 1 GB` `mongo`)

`python3 scripts/perf-gate.py --mode target-20` passed **10 / 10**:

| Priority | Metric | Phase 1 Baseline | Phase 2 Optimized | Improvement |
|---|---|---:|---:|---:|
| **P0** | Mixed Max Sustainable Concurrent Users (P95 ≤ 250ms, Err ≤ 1%) | `10 VUs` | **`160 VUs`** | **+1,500.0%** |
| **P0** | Mixed Max Sustainable / Peak Throughput | `102.60 req/s` | **`1,071.90 req/s`** | **+944.7%** |
| **P0** | Read/Clearance Stress Avg Throughput | `199.23 req/s` | **`606.37 req/s`** | **+204.4%** |
| **P0** | Gate Scan Write Burst Avg Throughput | `80.18 scans/s` | **`449.64 scans/s`** | **+460.8%** |
| **P0** | `GET /gate/logs` P95 Latency | `896.14 ms` | **`319.74 ms`** | **+64.3%** |
| **P0** | Blazor SSR & Static Assets Throughput / P95 | `40.70 req/s` / `11,513 ms` | **`1,096.08 req/s`** / **`163.89 ms`** | **+2,593%** / **-98.6%** |
| **P1** | Mixed Web CPU per Request | `11.87 CPU-ms/req` | **`1.17 CPU-ms/req`** | **+90.1%** |
| **P1** | Mixed MongoDB Ops per Request | `6.87 ops/req` | **`3.12 ops/req`** | **+54.6%** |
| **P1** | Mixed Web Peak Memory RSS | `462.53 MB` | **`170.71 MB`** | **+63.1%** |
| **P1** | Gate Scan Web CPU per Scan | `12.23 CPU-ms/scan` | **`2.21 CPU-ms/scan`** | **+82.0%** |
| **P1** | Soak (2 min @ 25 VUs) P95 Latency / Peak RSS | `2,521 ms` / `486.12 MB` | **`9.68 ms`** / **`180.15 MB`** | **-99.6%** / **-62.9%** |

## Consequences

- **Positive:** Single-instance capacity exceeds 1,000 RPS and 160+ concurrent active users within a `512 MB` container while keeping peak RSS under `210 MB`, and horizontal scale-out behind Nginx or Kubernetes HPA is ready with zero duplicate background sweeps.
- **Trade-offs:** Short-TTL read-through caches (3–15s) introduce up to 3–5 seconds of eventual consistency for profile/org/summary reads across distinct replicas (0 ms on the writing replica); revocation/clearance/event-store writes remain immediately consistent on MongoDB.
- **Ongoing Governance:** `perf/baseline.json` is updated to the Phase 2 high-water mark so future PRs can run `scripts/perf-gate.py --mode regression` against it.
