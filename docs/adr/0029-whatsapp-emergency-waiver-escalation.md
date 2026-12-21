# ADR-0029: 1-Tap WhatsApp 72h Emergency Waiver Escalation

- **Status:** Accepted
- **Date:** 2026-12-21
- **Deciders:** DocumentaWeb Engineering & Product Strategy (MiroFish Round 6 P0)
- **Related:** [ADR-0010](0010-gatepass-compliance-domain-and-clearance-engine.md), [ADR-0022](0022-latam-phase-l2-southern-cone-clause-registry-whatsapp.md), [ADR-0023](0023-whatsapp-media-ingest.md), [MiroFish Market Analysis](../strategy/mirofish-market-analysis.md)

---

## Context

Our 6-round MiroFish multi-agent market simulation identified **06:00 AM gate-line deadlocks** as the single biggest frontline adoption risk for subcontractors and plant HSE directors: when a driver sends a blurry or borderline document via WhatsApp and deterministic statutory/OCR pre-verification flags a mismatch, waiting hours for a manual portal review halts trucks at the gate.

However, **four-eyes control and HostAdmin sovereignty** are non-negotiable legal invariants under LATAM joint-liability statutes (*Art. 30 LCT* in Argentina, *Ley 20.123* in Chile). Contractors and AI models must never self-approve credentials or self-grant temporary waivers.

## Decision

We implement an audited, **1-Tap WhatsApp `"Request 72h Emergency Waiver"` Escalation** flow that unblocks gate lines in seconds without weakening HostAdmin authority:

1. **Persistent Emergency Waiver Request Queue (`Documenta.Domain/GatePass/EmergencyWaiverRequests.cs`):**
   - `IEmergencyWaiverRequestStore` (`InMemoryEmergencyWaiverRequestStore` + `MongoEmergencyWaiverRequestStore` backed by `gp_waiver_requests`).
   - `EmergencyWaiverEscalationService` enforces `1 <= durationHours <= 72`, credential-level idempotency (preventing duplicate escalation spam), and strict `actor.CanManageHostTenant(tenantId)` (`HostAdmin` / `PlatformAdmin`) authorization for resolution.
   - Approving a request dispatches the existing append-only CQRS commands (`GrantWorkerWaiverCommand` / `GrantEquipmentWaiverCommand`) so the temporary waiver is recorded in the SHA-256 hash-chained event store and immediately honored by `ClearanceEvaluator`.
   - New `NotificationEventType` values (`EmergencyWaiverRequested`, `EmergencyWaiverDenied`) alert HostAdmins via webhooks/SMTP and notify the contractor back in WhatsApp upon approval or denial.

2. **WhatsApp 1-Tap Interactive Button & Session State (`Documenta.Web/WhatsApp/`):**
   - `IWhatsAppSender` adds `SendInteractiveButtonsAsync` (Meta Cloud API `type: "interactive"` reply buttons, with text fallback for stubs).
   - `LatamL2Endpoints.ParseOne` extracts Meta Cloud `interactive.button_reply.id` / `list_reply.id` payloads alongside standard text messages.
   - When `WhatsAppConversationEngine.SubmitAsync` detects pre-check mismatches (`Mismatches.Count > 0`) or unreadable scans (`ConfidenceScore < 0.25`), the session transitions to `WhatsAppSessionStep.AwaitingWaiverEscalation` and `WhatsAppIngestService` sends a 2-button interactive prompt (`waiver:72h` / `waiver:skip`, with numeric `"1"` / `"2"` text fallback).
   - Clean submissions (`0` mismatches and readable confidence) close the session immediately without offering an emergency waiver.

3. **REST API & Host Reviews Inbox (`Documenta.Web/EmergencyWaiverEndpoints.cs`, `HostReviews.razor`):**
   - `GET /api/v1/tenants/{tenantId}/waiver-requests`
   - `POST /api/v1/tenants/{tenantId}/waiver-requests`
   - `POST /api/v1/tenants/{tenantId}/waiver-requests/{requestId}/approve`
   - `POST /api/v1/tenants/{tenantId}/waiver-requests/{requestId}/deny`
   - `/host/reviews` surfaces pending escalations in a dedicated **Emergency Waiver Escalations (`<= 72h`)** panel with 1-click **Approve 72h Waiver** / **Deny Request** buttons (localized via `IUiLocalizer` across `en`, `es`, `pt-BR` with zero new hardcoded Razor literals).

4. **Verification:**
   - Unit + bUnit tests in `Documenta.Tests/WhatsAppEmergencyWaiverTests.cs`.
   - Mounted black-box E2E suite in `e2e/phases/phase_07_whatsapp_emergency_waiver.py` auto-discovered by `./scripts/e2e-harness.sh` (Stage 4 of `./scripts/ci-local.sh`).

## Alternatives Considered

- **Auto-granting a 24h waiver when OCR confidence is borderline:** Rejected — violates HostAdmin legal accountability and exposes the Host company to *Responsabilidad Solidaria* claims.
- **Requiring contractors to log into the web portal to request a waiver:** Rejected — drivers at 06:00 AM on flaky 3G/4G already use WhatsApp; forcing a web login defeats the frontline UX advantage.

## Consequences

- **Positive:** Eliminates 06:00 AM gate-line deadlocks while keeping every `<= 72h` waiver explicitly approved by a `HostAdmin` and immutably audited in the event stream.
- **Neutral:** Adds one MongoDB collection (`gp_waiver_requests`) with compound `(TenantId, Status, RequestedAtUtc)` and `(TenantId, CredentialId)` indexes.
