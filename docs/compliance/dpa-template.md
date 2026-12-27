# Data Processing Agreement (DPA) Template — Documenta GatePass

> **Governing Laws:** Argentina (*Ley 25.326*), Chile (*Ley 21.719*), Mexico (*LFPDPPP*), Brazil (*LGPD Lei 13.709/2018*), and GDPR Art. 28.

1. **Roles:** The Host Company acts as **Data Controller** (*Responsable / Controlador*). DocumentaWeb (or its self-hosted operator) acts strictly as **Data Processor** (*Encargado / Operador*). Four-eyes compliance approval decisions remain the Controller's sole legal responsibility.
2. **Categories of Data:** Contractor company tax IDs (`CUIT`/`RUT`/`RFC`/`NIT`/`RUC`/`CNPJ`), worker identity/training/medical fitness certificates (`EMO`/`ASO`), and gate entry/exit timestamps.
3. **Security Measures:**
   - Encryption in transit (TLS 1.2+) and per-subject AES-256-GCM envelope sealing (`SubjectPiiCrypto`) for Right-to-Erasure crypto-shredding.
   - Fail-closed ClamAV `INSTREAM` malware scanning on inbound evidence.
   - Optional **Sensitive PII Link-Only Mode** (`PUT /api/v1/tenants/{tenantId}/privacy-policy`) keeping medical/payroll PDFs off third-party messaging servers.
   - Tamper-evident SHA-256 hash-chained audit logs (`verify-chain`).
4. **Data Subject Rights (ARCO / LGPD Art. 18):** Supported via `POST /api/v1/tenants/{tenantId}/compliance/subjects/{subjectId}/erase` (crypto-shredding subject keys while preserving immutable SHA-256 event chains).
5. **Breach Notification:** Processor notifies Controller without undue delay and within **72 hours** per [incident-response-72h.md](incident-response-72h.md).
