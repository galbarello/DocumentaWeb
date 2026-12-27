# 72-Hour Security Incident & Breach Response Runbook

1. **T+0h–2h (Containment & Triage):**
   - Inspect OTel/Grafana LGTM logs and run `dotnet run --project Documenta.Console -- verify-chain` to verify SHA-256 event-store integrity.
   - If credentials/tokens are suspected compromised: rotate JWT signing keys, revoke refresh-token families, and rotate per-tenant `ES256` gate JWKS keys.
2. **T+2h–24h (Forensic Scope & Evidence Preservation):**
   - Export signed Legal Audit Pack (`GET /api/v1/tenants/{tenantId}/exports/legal-audit-pack.zip`) and inspect `GET /api/v1/tenants/{tenantId}/compliance/posture`.
   - If a specific subject's PII requires immediate erasure, execute `POST /api/v1/tenants/{tenantId}/compliance/subjects/{subjectId}/erase`.
3. **T+24h–72h (Controller & Regulatory Notification):**
   - Notify affected Host Company Controllers within **72 hours** with scope, affected tenant IDs, remediations taken, and `manifest.sha256` forensic bundle.
