# Subprocessor Register — Documenta GatePass

| Subprocessor | Purpose | Data Processed | Opt-Out / Self-Hosted Alternative |
|---|---|---|---|
| **MongoDB 8.0 / Atlas** | Append-only event store, read projections, subject key vault | Tenant compliance events, projections, encrypted DEKs | 100% self-hosted MongoDB 8.0 container |
| **MinIO / AWS S3** | Private evidence PDF/image vault | Uploaded certificates (`ART`, `F.931`, `F30-1`, `EMO`) | Self-hosted MinIO (air-gapped Docker) |
| **Meta WhatsApp Cloud API** | Optional contractor chat intake & 72h waiver buttons | Phone number, non-sensitive PDFs *(Link-Only mode blocks PII)* | Disable WhatsApp or enable `WhatsAppLinkOnlyForSensitivePii` |
| **OpenRouter / Google Gemini / BYOAI** | Optional multimodal OCR pre-verification on scans | Compacted text/images (`<= 3,500` chars) | **Local Tier-0** (`$0`) or self-hosted **Ollama** (`ADR-0017`) |
