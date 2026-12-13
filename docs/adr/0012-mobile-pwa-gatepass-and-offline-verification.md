# ADR-0012: Mobile PWA GatePass, Offline ES256 Verification & Role-Aware Blazor UIs

- **Status:** Accepted
- **Date:** 2026-12-12
- **Deciders:** DocumentaWeb Engineering

## Context

Following Phases 1–3 ([ADR-0009](0009-multitenant-auth-jwt-and-s3-storage.md), [ADR-0010](0010-gatepass-compliance-domain-and-clearance-engine.md), and [ADR-0011](0011-signed-qr-gate-api-and-muster.md)), **Documenta GatePass** requires its Phase 4 frontend and Progressive Web App (PWA) layer (`feat/mobile-pwa-gatepass`):

1. **Offline-Resilient Field Scanning & Contractor Badge Access:** Gate controllers operating in industrial dead zones and contractors presenting QR access badges at remote perimeters need an installable PWA capable of verifying ES256 signed QR tokens cryptographically in the browser, checking cached revocations, queuing Entry/Exit scans in IndexedDB, and syncing via `/api/v1/tenants/{tid}/gate/scans/sync` once connectivity returns.
2. **Air-Gapped & Chiseled `.NET 10` Compatibility:** Consistent with [ADR-0004](0004-docker-chiseled-deployment-strategy.md) and [ADR-0005](0005-blazor-web-app-ui-architecture.md), all CSS, JS, PWA assets, and QR scanning logic must be 100% self-hosted in `Documenta.Web/wwwroot/` with zero external CDN dependencies, while supporting `.NET 10` `MapStaticAssets()` build-time filename fingerprinting.
3. **`InteractiveServer` Offline Behavior:** Because `App.razor` renders with `@rendermode="InteractiveServer"`, Blazor `@onclick` handlers cannot execute when SignalR is disconnected or when a page loads from the Service Worker cache offline.
4. **Complete Role-Specific Operational Workflows:** Each GatePass persona (`GateController`, `ContractorWorker`/`ContractorAdmin`, `HostAdmin`, `HostComplianceReviewer`, `Auditor`) needs dedicated views while keeping `/` (`Home.razor`), `/host/policies` (`HostPolicies.razor`), and all backend CQRS/ES contracts intact.

## Decision

### 1. Self-Hosted PWA Shell & Fingerprint-Aware Service Worker
- Added `Documenta.Web/wwwroot/manifest.webmanifest`, `Documenta.Web/wwwroot/icons/gatepass-icon.svg`, and `Documenta.Web/wwwroot/service-worker.js`, linked from `Documenta.Web/Components/App.razor`.
- Partitioned caching into `SHELL_CACHE` (`/`, `/gate/scan`, `/contractor/wallet`, `app.css`, `js/qr-scanner.js`, `manifest.webmanifest`, `icons/gatepass-icon.svg`) and `DATA_CACHE` (`/.well-known/gate-jwks/*`, `/api/v1/tenants/*/gate/revocations`, `/api/v1/tenants/*/workers/*/qr*`, `/api/v1/tenants/*/equipment/*/qr*`).
- Restricted precaching and runtime caching strictly to `response.ok && !response.redirected && response.type === 'basic'` so unauthenticated redirects to `/login` or `401`/`403` responses are never stored as app shells.
- Matched `.NET 10` `MapStaticAssets()` fingerprinted `.css`/`.js` URLs via regex while bypassing non-GET requests, `/_blazor*`, and `/_framework/*`.

### 2. Browser Web Crypto ES256 Verification, Mixed-Endian GUID Parity & Offline DOM Fallback (`wwwroot/js/qr-scanner.js`)
- **Self-Hosted Camera Scanner:** Uses native browser `BarcodeDetector` (`formats: ['qr_code']`) with frame debounce and `<canvas>` viewfinder + manual QR token paste fallback when `BarcodeDetector` is unavailable (zero third-party CDN scripts).
- **Web Crypto ES256 Verification:** Imports tenant P-256 public keys from `jwks:{tid}` (`crypto.subtle.importKey('jwk', ...)`) and verifies 64-byte IEEE P1363 signatures (`crypto.subtle.verify({ name: 'ECDSA', hash: { name: 'SHA-256' } }, ...)`) against ASCII `headerB64.payloadB64`. Explicitly denies tokens when keys or revocations snapshots are not cached (`UNKNOWN-KEY`, `REVOCATIONS-NOT-CACHED`), when `exp <= now` (`TOKEN-EXPIRED`), when `isRevokedOrInactive` is true (`SUBJECT-REVOKED`), or when `claims.ver < current.badgeVersion` (`BADGE-REVOKED`).
- **Mixed-Endian `.NET Guid` Decoding:** Decodes the 16-byte `claims.sub` Base64Url buffer produced by `Guid.ToByteArray()` using `[3,2,1,0]-[5,4]-[7,6]-[8,9]-[10..15]` byte ordering so browser-decoded `SubjectId` values match `GateSubjectBadgeStatus.SubjectId` in `/gate/revocations`.
- **IndexedDB Queue & Sync (`documenta-gatepass-db`):** Stores `kv` snapshots and tenant-partitioned `scanQueue` records, sends numeric `GateDirection` (`0` = Entry, `1` = Exit) to `POST /api/v1/tenants/{tid}/gate/scans/sync`, and deletes only records acknowledged as `Synced` or `Duplicate` on `response.ok`.
- **Pure Client-Side Offline Fallback Controllers:** When `!navigator.onLine` or SignalR is disconnected, `[data-gp-offline-controller="gate-scan"]` and `[data-gp-offline-controller="contractor-wallet"]` DOM hooks execute offline ES256 verification, render GREEN/RED verdict cards, queue scans, auto-sync on `online`, and hydrate cached contractor QR badges from IndexedDB while `html.gp-offline` suppresses `#components-reconnect-modal` and `#blazor-error-ui`.

### 3. Mobile-Responsive Light/Dark & Print CSS (`Documenta.Web/wwwroot/app.css`)
- Extended the existing Light/Dark CSS token system with mobile touch targets (`min-height: 44px`), fullscreen `.scanner-frame`, high-contrast `.verdict-granted` / `.verdict-denied` cards, two-column `.direction-toggle` controls, white quiet-zone `.qr-svg-wrap` containers for reliable scanning in dark mode, and `@media print` rules for `.sticker-card` equipment QR stickers.

### 4. Role-Aware Navigation, Demo Site Alignment & Six Phase 4 Blazor Views
- **Authentication Guarding (`ICurrentActorService.IsAuthenticated`):** Because `BlazorCurrentActorService.AnonymousTenantActor` assigns `GatePassRole.Auditor` to unauthenticated visitors, `NavMenu.razor` and all Phase 4 pages enforce `ActorService.IsAuthenticated` alongside `ActorService.TenantActor` role helpers (`HostGateLogs.razor` suppresses all gate log and muster queries when unauthenticated).
- **Demo User Site Alignment (`AuthOptions.cs`):** Aligned `gate1.AssignedSiteId` (`Diego Morales (Gate)`) from `"site-north"` to `"plant-north"` to match `GatePassSampleSeeder`.
- **Six New Blazor Routes (preserving `/` and `/host/policies`):**
  1. `/gate/scan` (`GateScan.razor`): Camera/manual QR scanner, `Entry`/`Exit` toggle, instant GREEN/RED verdict cards, online/offline status & IndexedDB sync controls, recent logs, and live On-Site Muster summary.
  2. `/contractor/wallet` (`ContractorWallet.razor`): Personal digital QR badge (inline SVG + cached PNG + IndexedDB backup), compliance checklist with expiry countdowns, mobile multipart evidence upload (`/api/v1/tenants/{tid}/evidence` + `SubmitCredentialCommand`, passing `ContractorOrgId` slug for company-scoped rules), and printable equipment QR stickers.
  3. `/host/profiles` (`HostProfiles.razor`): Create Risk Profiles (`CreateComplianceProfileCommand`), inspect rules, remove rules (`RemoveComplianceRuleCommand`), and add rules per profile (`AddComplianceRuleCommand`).
  4. `/host/contractors` (`HostContractors.razor`): Tabbed onboarding for Contractor Companies (`RegisterContractorOrgCommand`), Solo/Independent Contractors (`RegisterSoloContractorCommand`), Workers (`RegisterWorkerCommand`), and Equipment (`RegisterEquipmentCommand`); live `ClearanceEvaluator` roster posture; Suspend/Reinstate controls; and time-boxed Emergency Waivers (`GrantWorkerWaiverCommand` / `GrantEquipmentWaiverCommand`, without client-side duration clamping so `> 72h` surfaces `DomainError("invalid-waiver-duration")`).
  5. `/host/reviews` (`HostReviews.razor`): Status-filtered compliance review inbox with per-credential `ReviewDraft` isolation, evidence download/preview links, editable nullable `VerifiedExpiresAtUtc`, Approve (`four-eyes-violation` surfaced on self-submission), Reject (`RejectCredentialCommand`), and Revoke (`RevokeCredentialCommand`).
  6. `/host/gate-logs` (`HostGateLogs.razor`): SHA-256 chain integrity banner linked to `/status`, filterable Entry/Exit audit log table, and Live On-Site Muster List (`GateCheckService.GetMusterAsync`).

## Alternatives Considered

- **Third-Party CDN QR Scanner Libraries (`html5-qrcode` / `jsQR` from external CDNs):** Rejected to guarantee 100% air-gap compatibility, strict self-hosted asset integrity, and zero external network dependencies.
- **Migrating `Documenta.Web` from `InteractiveServer` to Blazor WebAssembly:** Rejected to preserve the existing `.NET 10` server-rendered architecture and direct domain-service injection while achieving full offline gate scanning and badge display via targeted client-side Web Crypto + IndexedDB fallback controllers.
- **Disabling the Approve Button on Self-Submitted Credentials in `/host/reviews`:** Rejected in favor of displaying a `"Self-submitted"` indicator while keeping the action testable so backend four-eyes invariants (`four-eyes-violation`) remain visibly enforced.

## Consequences

### Positive
- Gate controllers can verify ES256 badges, check cached revocations, and queue Entry/Exit scans completely offline without SignalR connectivity, reconciling automatically via idempotent server sync.
- Contractors and solo workers can view cached QR access badges, track rule-by-rule expiry countdowns, upload renewed evidence from mobile cameras, and print equipment QR stickers.
- Host administrators, compliance reviewers, and auditors gain dedicated role-scoped operational views backed by the existing event-sourced CQRS handlers and SHA-256 hash-chained audit logs.

### Trade-offs & Follow-ups
- Browsers without native `BarcodeDetector` support (such as Firefox or headless Chromium) use the local `<canvas>` viewfinder paired with manual QR token paste / demo badge selection rather than bundling a large WASM/JS decoder; a self-hosted WASM decoder can be dropped into `qr-scanner.js` later without API changes.
- Offline fallback DOM controllers mirror the online Blazor markup via `#gate-verdict-host` and `#wallet-offline-badge-host`; future UI adjustments to verdict or badge cards should keep those element IDs synchronized.

## Verification Criteria

- **bUnit 2.10.x & Static Asset Checks (`Documenta.Tests/GatePassPhase4UiTests.cs`):** Covers all six Phase 4 routes, GREEN/RED verdict cards, role & unauthenticated `IsAuthenticated` guards (`NavMenu`, `/gate/scan`, `/host/gate-logs`), domain error surfaces (`four-eyes-violation`, `invalid-waiver-duration`), `ContractorOrg` slug `SubjectId` submission, offline DOM hooks, and zero-CDN / Web Crypto / IndexedDB / fingerprint-safe caching assertions on `manifest.webmanifest`, `service-worker.js`, `qr-scanner.js`, and `app.css`.
- **Solution Gate:** `./scripts/checks.sh` passes with 0 warnings and 0 errors (`TreatWarningsAsErrors=true`).
