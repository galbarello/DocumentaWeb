# ADR-0023: WhatsApp Media Ingest — Security Model and Conversational Submit

- **Status:** Accepted
- **Date:** 2026-12-14

## Context
Contractors want to send documents by WhatsApp. WhatsApp has no login, so phone possession is the credential, and media
arrives from Meta's CDN through a webhook that must answer fast and tolerate retries.

## Decision
1. **Async processing.** The webhook verifies the HMAC signature, parses messages and only enqueues them on a bounded
   single-consumer channel (`WhatsAppIngestQueue`); a full queue answers 503 so Meta retries. `WhatsAppIngestWorker`
   processes sequentially, preserving per-phone ordering.
2. **Idempotency.** Every message id is recorded (`IWhatsAppMessageDeduper`; Mongo `gp_whatsapp_seen` with 7-day TTL).
3. **Identity.** A link (`WhatsAppContactLink`) is created by an authenticated host/contractor admin, scoped to one
   tenant + contractor org, optionally locked to one worker (`WorkerId`). Linking a phone already actively linked elsewhere
   returns 409; links can be revoked (`DELETE …/whatsapp-link/{phone}`), and revoked links get the "not linked" reply.
   Submissions act as a **synthetic, org-scoped submit-only actor**; approval always remains with host reviewers.
4. **Media safety.** Two-step Graph download with https + host allow-list (SSRF guard), no redirects, streaming size cap
   (`BlobStorage:MaxFileSizeBytes`), 30 s timeout, and **magic-byte type detection** (PDF/JPEG/PNG/WebP); declared MIME is ignored.
   `IMalwareScanner` is a seam (no-op by default); see ADR-0024.
5. **Abuse control.** Per-phone sliding window (`WhatsApp:MaxMediaPerHour`, default 10).
6. **Observability.** Counter `documenta.whatsapp.media{outcome}`; message content is never logged.
7. **Conversational Submit (PR B).**
   - Validated media is stored immediately via `IBlobStorage.PutEvidenceAsync` and tracked in `IWhatsAppSessionStore`
     (Mongo `gp_whatsapp_sessions` with TTL index on `ExpiresAtUtc`, 30-minute timeout; in-memory fallback).
   - Zero-token hint detection (`WhatsAppPrompts.InspectDocument`) pre-selects `F931`, `F30`, `F30-1`, or `No Repetición`
     rules plus billing period/expiry; single pending rules auto-select; worker/equipment rules support numbered picks or
     typed document/serial numbers (`WorkerId`-locked links skip subject selection and enforce `ContractorWorker` scope).
   - Submissions run under `WhatsAppActorFactory.CreateActor(link)` (`whatsapp:<sha256-12>`), trigger
     `CredentialPreVerificationCoordinator`, and reply with localized (`es`/`pt`/`en`) pre-check findings.
   - Reviewer rejections dispatch proactive 24h-safe template alerts via `WhatsAppNotificationBridge` when
     `WhatsApp:Templates:CredentialRejected` is configured, degrading cleanly to logs otherwise.

## Consequences
- Webhook replies are asynchronous; tests poll the sender.
- Single consumer limits throughput to one message at a time per instance; horizontal scale needs a shared queue (future).
- Dedupe table and session state are per-database, so multiple replicas are safe for idempotency.
