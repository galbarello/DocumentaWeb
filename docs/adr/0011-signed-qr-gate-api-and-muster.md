# ADR-0011: Signed QR Gate API, Per-Tenant ES256 JWKS, Offline Sync, SHA-256 Gate Logs & On-Site Muster Projection

- **Status:** Accepted
- **Date:** 2026-12-12
- **Deciders:** DocumentaWeb Engineering

## Context

Following Phase 1 ([ADR-0009](0009-multitenant-auth-jwt-and-s3-storage.md)) and Phase 2 ([ADR-0010](0010-gatepass-compliance-domain-and-clearance-engine.md)) — and building directly on `origin/master` after PR #8 (`feat/compliance-domain-rules`) merged into commit `2ae76fe` — **Documenta GatePass** requires a Phase 3 backend gate execution layer (`feat/signed-qr-gate-api`) that bridges compliance readiness to physical site entry and exit:

1. **Cryptographically Verifiable Offline-Capable Badges & Equipment Stickers:** Gate scanners at industrial sites frequently operate in intermittent or dead-zone connectivity. QR credentials must be compact enough for reliable camera scanning (~280–385 bytes), self-contained with subject/profile/version claims, cryptographically signed per tenant using asymmetric keys (`ES256`), and verifiable offline against a public JWKS endpoint (`/.well-known/gate-jwks/{tid}`) and cached revocation feed (`/gate/revocations`).
2. **Chiseled Container & Zero-Script Constraints:** `Documenta.Web` deploys on `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` ([ADR-0004](0004-docker-chiseled-deployment-strategy.md)), which has no `libgdiplus` / `System.Drawing` native libraries. QR SVG and PNG rendering must be 100% managed `.NET` with zero external script or tool delegation.
3. **Tamper-Evident Gate Audit Trail & Reconciliation:** Every online and synced offline gate check (`GateDirection.Entry` and `GateDirection.Exit`) must append to a SHA-256 hash-chained event stream without altering `Documenta.Infrastructure/**` ([ADR-0007](0007-cryptographic-event-hash-chaining.md)), reconcile duplicate offline `ScanId` submissions idempotently, and flag post-hoc revocation or clearance discrepancies without false-flagging legitimate offline denials.
4. **Live On-Site Muster List:** Safety officers need an accurate, site-scoped real-time count and roster of all workers and equipment physically inside a perimeter, including safe check-out semantics when a credential expires while a subject is already on-site.

*(Scope note: Phase 3 delivers backend domain/event-store logic, REST APIs, `QRCoder` SVG/PNG rendering, automated tests, and this ADR; Blazor/PWA scanner views remain deferred.)*

## Decision

### 1. Per-Tenant ES256 Signing Keys, Public JWKS & Revocations Feed
- **Key Storage (`Documenta.Domain/GatePass/TenantSigningKeys.cs`):**
  - Defined `ITenantSigningKeyStore` with `InMemoryTenantSigningKeyStore` and `MongoTenantSigningKeyStore` (persisted in MongoDB collection `gp_signing_keys` with unique index `ux_gp_signing_keys_tenant_kid` on `(TenantId, KeyId)` and `ix_gp_signing_keys_tenant_active` on `(TenantId, IsActive)`).
  - Keys use NIST P-256 (`ECDsa.Create(ECCurve.NamedCurves.nistP256)`). Each key receives a compact 8-character lowercase hex `KeyId` derived from the SHA-256 of its SubjectPublicKeyInfo (`spki`) to minimize JWS header size.
  - Cold-start key creation in `MongoTenantSigningKeyStore` is serialized with a per-tenant `SemaphoreSlim` and falls back to reading an existing active key on duplicate-key races.
  - `RotateKeyAsync` retires prior active keys (`IsActive = false`, `RetiredAtUtc = now`) and inserts a new active key while retaining retired public keys so already-issued, non-expired badges remain verifiable during rollover.
- **Public JWKS (`GET /.well-known/gate-jwks/{tenantId}`):**
  - Exposed anonymously with zero private key fields (`JsonWebKeyDto`: `kty: "EC"`, `crv: "P-256"`, `use: "sig"`, `alg: "ES256"`, `kid`, `x`, `y`).
  - **Slug & DoS Guard:** Validates `tenantId` against `^[a-z0-9][a-z0-9-]{0,62}[a-z0-9]$` (returning `400 Bad Request` on invalid slugs) and passes `createIfMissing: false` when the tenant has no records in `IGatePassReadStore`, returning an empty `{"keys":[]}` instead of minting keys for arbitrary unknown slugs.
- **Revocations Feed (`GET /api/v1/tenants/{tenantId}/gate/revocations`):**
  - Restricted to host-wide reader roles (`PlatformAdmin`, `HostAdmin`, `HostComplianceReviewer`, `GateController`, `Auditor`). Returns both `RevokedOrInactive` subjects and `AllSubjects` with current `BadgeVersion`, subject status, and contractor organization status so offline scanners detect both status revocations and superseded `ver < current.BadgeVersion`.

### 2. Compact ES256 Signed QR JWS (`GateQrTokenService`)
- **JWS Compact Format:** `Base64Url(Header) + "." + Base64Url(Payload) + "." + Base64Url(Signature)`:
  - Header omits `"typ"` (`{"alg":"ES256","kid":"<8-char-kid>"}`) to preserve QR symbol density.
  - Signature uses `ECDsa` P-256 with `HashAlgorithmName.SHA256` and `DSASignatureFormat.IeeeP1363FixedFieldConcatenation` (64-byte `r || s`, per RFC 7515/7518 — not ASN.1 DER).
  - Verification strictly requires `alg == "ES256"` (rejecting `alg=none` and `HS256`), matching `claims.Tid == tenantId`, and a `kid` owned by that same tenant.
- **Compact Claims (`GateQrClaims`, ~280–385 bytes total JWS):**
  - `tid` (normalized tenant slug), `sub` (22-character unpadded `Base64Url` of the 16-byte subject `Guid`, saving 10–14 bytes over hex/hyphenated formats), `typ` (`"worker"` | `"equipment"`), `org` (normalized `ContractorOrgId`), `ver` (`BadgeVersion`), `lbl` (subject name/label capped at 24 characters), `prf` (sorted distinct profile codes), `iat`, and `exp`.
- **Issuance Invariants & Expiry Cap:**
  - `IssueWorkerQrTokenAsync` and `IssueEquipmentQrTokenAsync` verify subject existence first (`AggregateNotFoundException` -> `404 Not Found`) and evaluate live clearance via `ClearanceEvaluator` (`clearance-denied` -> `409 Conflict` when `!decision.IsGranted`).
  - Token `exp` is strictly capped at `min(decision.ValidUntilUtc, now + 7 days)`, forcing periodic badge refresh while supporting multi-day offline gate resilience.

### 3. Zero-`libgdiplus` QR Rendering (`QRCoder` `1.9.0`)
- Added `QRCoder` `1.9.0` centrally in `Directory.Packages.props` and referenced it from `Documenta.Web/Documenta.Web.csproj`.
- Implemented `Documenta.Web/GateQrRenderer.cs` using `QRCodeGenerator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M)` with `SvgQRCode` (`image/svg+xml`) and `PngByteQRCode` (`image/png`).
- Exposed JSON token (`/qr`), SVG (`/qr.svg`), and PNG (`/qr.png`) endpoints for workers and equipment under `/api/v1/tenants/{tenantId}/...`, enforcing tenant/host-reader or owning-`ContractorOrgId` authorization and optional `?siteId=` clearance scoping.
- Uses zero `System.Drawing` or `libgdiplus` dependencies (100% compatible with `10.0-noble-chiseled`) and zero external script delegation.

### 4. Online Gate Scan & Offline Scan Sync (`GateCheckService`)
- **Online Gate Scan (`POST /api/v1/tenants/{tenantId}/gate/scan`):**
  - Enforces site-scoped `TenantAuthorizationGuard.EnsureGateController(actor, tenantId, req.SiteId)` and `.DisableAntiforgery()` for API callers.
  - Performs an idempotency pre-check when `ScanId` is supplied, returning the prior `GateScanResponse` with `WasDuplicate = true`.
  - Verifies the ES256 JWS (`GateQrTokenService.VerifyTokenAsync`), evaluates live `ClearanceEvaluator`, verifies `claims.Ver == decision.BadgeVersion` (adding `BADGE-REVOKED` and forcing `DENIED` if superseded), enriches worker `PhotoStorageKey`, appends `GateAccessCheckedEvent`, and returns `200 OK` with `GRANTED`/`DENIED`, `Deficiencies`, `Warnings`, and `UsedTemporaryWaiver`.
- **Offline Scan Sync (`POST /api/v1/tenants/{tenantId}/gate/scans/sync`):**
  - Sorts submitted scans deterministically by `(ScannedAtUtc ascending, Direction ascending)` (`Entry = 0` before `Exit = 1`).
  - Reconciles duplicate `ScanId` entries idempotently (`SyncStatus = "Duplicate"` without emitting duplicate events).
  - Verifies cryptographic signature and structural claims with `validateExpiry: false`, then evaluates point-in-time `ScannedAtUtc` expiry (`expiredAtScan`) alongside live `ClearanceEvaluator` and `BadgeVersion` parity.
  - **Zero-False-Positive Discrepancy Rules:**
    - When `OfflineOutcome == "GRANTED"`, flags `INVALID-SIGNATURE`, `TOKEN-EXPIRED-AT-SCAN`, `BADGE-VERSION-SUPERSEDED`, or `POST-HOC-DEFICIENCY` entries (`HasDiscrepancy = true`).
    - When `OfflineOutcome == "DENIED"` and `LiveOutcome == "DENIED"`, does **not** flag a discrepancy (the offline scanner rightly denied an expired/revoked/deficient credential); only flags `OFFLINE-DENIED-LIVE-GRANTED` if live clearance is actually `GRANTED`.
    - Does not falsely flag a valid offline scan whose 7-day `exp` elapsed later before sync when `!expiredAtScan` and `LiveOutcome == "GRANTED"`.

### 5. `GateCheckAggregate`, Per-Site SHA-256 Hash Chaining & On-Site Muster Projection
- **Per-Site Aggregate & Hash Chain (`Documenta.Domain/GatePass/GateCheckAggregate.cs`):**
  - Every `Entry` and `Exit` check for `(tenantId, siteId)` targets a deterministic stream `Guid` computed via `GateCheckAggregate.GetSiteStreamId(tenantId, siteId)` (`SHA256("gate-check:{tid}:{siteId}")[..16]`).
  - `GateAccessCheckedEvent` inherits `GatePassEvent : Event`, so `MongoStore` and `InMemoryEventStore` automatically compute `PreviousHash` -> `EventHash` via `EventHashCalculator` and verify integrity via `EventChainVerifier` ([ADR-0007](0007-cryptographic-event-hash-chaining.md)) with zero changes to `Documenta.Infrastructure/**`.
  - `GateCheckAggregate` reconstructs `_processedScanIds` during event replay (`Apply(GateAccessCheckedEvent)`) to reject duplicate `ScanId` emissions at the aggregate level.
- **Dedicated Handler Serialization (`GateCheckCommandHandlers`):**
  - Added `GateCheckCommandHandlers(IRepository<GateCheckAggregate> gateCheckRepo)` (keeping Phase 2's `GatePassCommandHandlers` constructor untouched).
  - Serializes appends per `GateCheckAggregateId` with `ConcurrentDictionary<Guid, SemaphoreSlim>` — critical because `expectedVersion == -1` bypasses optimistic concurrency on first stream creation in `MongoStore`/`InMemoryEventStore` — and retries up to 5 times on `ConcurrencyException`.
- **Gate Logs (`GET /api/v1/tenants/{tenantId}/gate/logs`) & Muster Projection (`GET /api/v1/tenants/{tenantId}/gate/muster`):**
  - `GatePassReadModelProjector` projects `GateAccessCheckedEvent` into `gp_gate_logs` (`ux_gp_gate_logs_tenant_scan`, `ix_gp_gate_logs_tenant_site_time`) and `gp_muster` (`ux_gp_muster_tenant_site_subject`, `ix_gp_muster_tenant_onsite`), using `[BsonGuidRepresentation(GuidRepresentation.Standard)]` on all `Guid` fields.
  - `GetGateLogsAsync` executes `IEventStore.VerifyIntegrityAsync()` and filters `CompromisedEvents` to the tenant/site `GateAggregateId` stream(s), returning `ChainIntegrityValid` and `CompromisedGateEvents`.
  - **Muster Presence Semantics (with `LastEventAtUtc` chronological guard for out-of-order sync):**
    - `GateDirection.Entry`: marks `IsOnSite = true` on online `GRANTED` or offline `SignatureValid && OfflineOutcome == "GRANTED"` (ensuring someone admitted offline with a valid cryptographic badge appears on the safety muster list with `HasDiscrepancy = true` if revoked post-hoc).
    - `GateDirection.Exit`: marks `IsOnSite = false` whenever `SignatureValid == true` on online scans (even if clearance expired or was suspended while inside — recording `Outcome = "DENIED"` in `gp_gate_logs` without trapping the subject on the emergency muster list) or offline `SignatureValid && OfflineOutcome == "GRANTED"`.
    - Forged/invalid-signature scans (`!SignatureValid`) never mutate muster state.

## Alternatives Considered

- **HS256 Symmetric Shared Secrets for QR Badges:** Rejected because sharing HMAC secrets with field gate scanners breaks asymmetric trust boundaries and prevents public unauthenticated verification via `/.well-known/gate-jwks/{tid}`.
- **Including `System.Drawing` / `SkiaSharp` for QR PNG Generation:** Rejected to keep `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` free of native `libgdiplus` or platform-specific native dependencies; `QRCoder` `1.9.0` `PngByteQRCode` and `SvgQRCode` are pure managed `.NET`.
- **One Event Stream per Scan (`Guid.NewGuid()`) Instead of Per-Site `GateCheckAggregate`:** Rejected because isolated single-event streams cannot cryptographically order or link consecutive `Entry`/`Exit` events at a physical site.
- **Blocking `Exit` Muster Check-Out When Clearance Expires On-Site:** Rejected because physical evacuation muster lists must accurately reflect who has exited the perimeter even if a certificate expired mid-shift; the audit log still records `Outcome = "DENIED"` with deficiencies.

## Consequences

### Positive
- Gate badges and equipment stickers are compact (~280–385 bytes), offline-verifiable via standard ES256 JWKS, capped at `min(ValidUntilUtc, now + 7 days)`, and immediately revocable online via `BadgeVersion` bumps.
- Every site maintains a linear, tamper-evident SHA-256 hash chain across `Entry` and `Exit` checks using the existing `IEventStore` infrastructure (`MongoStore` and `InMemoryEventStore`), rebuildable deterministically via `GatePassReadModelProjector.RebuildFromStoreAsync`.
- Offline sync handles retries and out-of-order timestamps idempotently while distinguishing real security discrepancies from legitimate offline denials.
- QR SVG/PNG generation runs cleanly inside rootless chiseled `.NET 10` containers with zero native dependencies.

### Trade-offs & Follow-ups
- Serializing `GateCheckAggregate` writes per `(tenantId, siteId)` guarantees strict linear hash-chain ordering on standalone MongoDB without multi-document transactions, at the trade-off of single-writer concurrency per site (acceptable for physical gate scan rates; high-throughput multi-lane sites could shard streams per gate in a future ADR if needed).
- `RotateKeyAsync` is exposed on `ITenantSigningKeyStore` for programmatic/operational key rollover; scheduled automatic rotation and an admin key-rotation UI/CLI command can layer onto it in a follow-up.
- Scanner PWA / Blazor UI views consuming `/qr.svg`, `/gate/scan`, `/gate/scans/sync`, and `/gate/muster` are intentionally deferred to a subsequent frontend slice.

## Verification Criteria

- **Domain & Cryptography (`Documenta.Tests/GatePassSignedQrAndMusterDomainTests.cs`):** Verifies per-tenant ES256 key isolation and rotation, public-only JWKS export, compact JWS claims and `exp <= min(ValidUntilUtc, now + 7d)` capping, signature tampering / `alg=none` / cross-tenant `kid` rejection, `GateCheckAggregate` SHA-256 chain integrity, `BadgeVersion` revocation on online scans, `ScanId` idempotency and discrepancy detection (without false-flagging matching denials) on offline sync, Entry/Exit/expired-Exit/multi-site/out-of-order muster projection, and `RebuildFromStoreAsync` parity.
- **HTTP API & QR Rendering (`Documenta.Tests/GatePassPhase3ApiTests.cs`):** Verifies `/.well-known/gate-jwks/{tid}` (anonymous access, invalid slug `400`, unknown tenant empty `keys: []` DoS guard), `/gate/revocations` RBAC, `/qr`, `/qr.svg` (`image/svg+xml`), and `/qr.png` (`image/png` `89 50 4E 47` magic bytes) authorization (`403`/`404`/`409`), `POST /gate/scan`, `POST /gate/scans/sync`, `GET /gate/logs` (`ChainIntegrityValid == true`), and `GET /gate/muster`.
- **Solution Gate:** `./scripts/checks.sh` passes with zero errors and zero warnings (`TreatWarningsAsErrors=true`).
