# ADR-0013: Proactive Expiry Alert Worker (30/14/7/1 Days), Security Headers, and Cross-Tenant Penetration Verification

- **Status:** Accepted
- **Date:** 2026-12-12
- **Deciders:** DocumentaWeb Engineering

## Context

With Phases 1–4 complete ([ADR-0009](0009-multitenant-auth-jwt-and-s3-storage.md) through [ADR-0012](0012-mobile-pwa-gatepass-and-offline-verification.md)), **Documenta GatePass** enforces compliance rules, signed ES256 QR door scanning, offline verification, and role-aware PWA workflows. To reach production readiness (Phase 5), two operational and security gaps must be closed:

1. **Proactive Expiry Notification & Escalation:** Waiting until a worker or automated ladder is denied at the physical gate causes costly site delays. Host safety teams and contractor admins need proactive, deduplicated alerts at **30, 14, 7, and 1 days** before expiry (and upon expiration) across approved credentials, contractor contract windows, and active emergency waivers — automatically resolving once renewed credentials are approved.
2. **Defense-in-Depth Security Hardening:** Multi-tenant SaaS compliance platforms require baseline HTTP security headers (without breaking mobile PWA camera permissions) and automated cross-tenant + horizontal cross-contractor penetration tests proving zero leakage across every API surface.

## Decision

1. **Deterministic Expiry Alert Engine & Background Worker (`Documenta.Domain/GatePass/ExpiryAlerts.cs`, `Documenta.Web/ExpiryAlertBackgroundService.cs`):**
   - Classify expiry proximity into five explicit buckets (`ExpiryAlertBucket`: `Days30`, `Days14`, `Days7`, `Days1`, `Expired`).
   - Deduplicate alerts via a deterministic composite key `AlertKey = "{tenantId}:{subjectScope}:{subjectId}:{ruleCode}:{bucket}"`:
     - Repeated sweeps within the same threshold bucket update `LastEvaluatedAtUtc` and `DaysRemaining` while preserving `FirstDetectedAtUtc` and any existing acknowledgement.
     - Crossing into a tighter threshold bucket (e.g., `Days30` → `Days14` → `Days7` → `Days1` → `Expired`) generates a new unacknowledged alert and removes the superseded bucket alert, ensuring escalations are never silently suppressed.
     - Renewing a credential (approving a newer document with expiry `> 30` days) automatically removes the resolved alert on the next sweep.
   - Persist alerts in MongoDB (`MongoExpiryAlertStore` in `gp_expiry_alerts`, indexed on startup by `MongoIndexInitializer`) with an `InMemoryExpiryAlertStore` fallback for local/test runs.
   - Run `ExpiryAlertBackgroundService` on a configurable `PeriodicTimer` (`GatePass:ExpiryAlerts:ScanIntervalMinutes`, default 15 minutes) plus expose on-demand sweep and acknowledgement REST APIs (`GET /api/v1/tenants/{tid}/alerts/expiry`, `POST .../sweep`, `POST .../{alertId}/acknowledge`) and surface active alerts on `/` (`Home.razor`).

2. **Baseline HTTP Security Headers (`Documenta.Web/Program.cs`):**
   - Attach `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, and `Permissions-Policy: camera=(self), geolocation=(), microphone=()` via middleware, preserving `camera=(self)` for `/gate/scan` and `/contractor/wallet` while preventing clickjacking and MIME confusion.

3. **Automated Cross-Tenant & Horizontal Penetration Test Suite (`Documenta.Tests/GatePassSecurityPenetrationTests.cs`):**
   - Exercise every `/api/v1/tenants/{tid}/*` route with foreign-tenant JWTs (asserting `403 Forbidden`), same-tenant cross-contractor JWTs (`solo1` vs `apex-contractors`, asserting `403 Forbidden`), cross-tenant QR token replay, revoked `BadgeVersion` replay, S3 key path-traversal attempts, and HTTP security header assertions.

## Alternatives Considered

- **Storing expiry alerts as domain events inside the event store:** Rejected because periodic time-driven sweeps would bloat the SHA-256 hash-chained audit event store with noisy timer ticks; instead, alerts are derived deterministically from the canonical event-sourced compliance state and persisted in an indexed operational projection (`gp_expiry_alerts`).
- **One alert key without the threshold bucket:** Rejected because acknowledging a 30-day reminder would suppress urgent 7-day, 1-day, and expired escalations.

## Consequences

- Host admins, compliance reviewers, and contractor admins get deduplicated, auto-escalating, auto-resolving expiry visibility across credentials, contracts, and emergency waivers.
- Every future endpoint added to `/api/v1/tenants/{tid}/*` can be added directly to the penetration test matrix in `GatePassSecurityPenetrationTests.cs`.
- All 5 phases of the Documenta GatePass roadmap are complete and verified against `.NET 10` chiseled Docker + `mongo:8.0` + `minio`.
