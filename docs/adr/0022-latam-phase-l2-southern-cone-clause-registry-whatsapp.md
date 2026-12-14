# ADR-0022: LATAM Phase L2 — Statutory Clause Analyzer, Registry Connectors, WhatsApp Concierge

- **Status:** Accepted
- **Date:** 2026-12-14

## Context
Wave 1 (Argentina + Chile) needs statutory document checks that are cheap, deterministic and auditable, a
contractor channel where they already work (WhatsApp), and a seam for government registry validation.

## Decision
1. **`StatutoryClauseAnalyzer`** (Domain, pure, zero LLM tokens): detects AR *No Repetición*, ARCA F.931, CL F30 / F30-1
   "sin multas", verifies the host CUIT/RUT (check-digit validated) appears, and extracts/compares the `YYYY-MM`
   billing period (keyword-anchored, never guessed from arbitrary dates). Exposed at `POST /api/v1/latam/verify-clause`.
2. **`IGovernmentRegistryValidator`** with `OfflineRegistryValidator` (checksum, always on) and `HttpRegistryValidator`
   (configured per country via `Registry:{CC}:Endpoint` / `ApiKey`). Upstream failure degrades to offline and never blocks
   onboarding. Exposed at `POST /api/v1/latam/registry/lookup`. No vendor-specific scraping is shipped; the adapter targets a
   gateway contract (`found`, `status`, `legalName`).
3. **WhatsApp Business Cloud webhook** (`/webhooks/whatsapp`): HMAC-SHA256 (`X-Hub-Signature-256`) verified with constant-time
   compare, **fail-closed (503) when `WhatsApp:AppSecret` is unset**; deterministic intent routing (help / status / QR / due
   dates) in `es` / `pt` / `en` before any LLM; contractor phone linking via authenticated API with tenant/ownership guards.

## Consequences
- Phone-to-contractor links are in-memory (`WhatsAppContactDirectory`); they must be re-created after restart. A Mongo-backed
  directory is a follow-up.
- Inbound WhatsApp media is acknowledged and redirected to the portal; direct media download/ingest is a follow-up.
- Clause analysis is a standalone endpoint; wiring it into the pre-verification pipeline (needs host tax ID in the request)
  is a follow-up.
- Real ARCA/SII/DT integrations require a customer/vendor gateway and credentials (not included).

## Addendum (follow-ups, PR after #22)
- Phone links now persist via `IWhatsAppContactStore` (Mongo collection `gp_whatsapp_contacts` when `ConnectionStrings:MongoDb` is set; in-memory otherwise).
- `CredentialPreVerificationCoordinator` runs `StatutoryClauseAnalyzer` for `AR-` / `CL-` rules and appends findings to `Mismatches`.
  The host tax ID comes from `Latam:HostTaxIds:{tenantId}`; when unset the host check is skipped. Billing period comes from the credential.
- Still open: WhatsApp media download/ingest (needs rule/subject selection UX).

## Configuration
`WhatsApp:AppSecret`, `WhatsApp:VerifyToken`, `WhatsApp:PhoneNumberId`, `WhatsApp:AccessToken`, `WhatsApp:PortalUrl`,
`Registry:AR:Endpoint`, `Registry:CL:Endpoint` (+ `ApiKey`).
