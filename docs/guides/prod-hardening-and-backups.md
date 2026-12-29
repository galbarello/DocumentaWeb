# Production Hardening, Local/Prod TLS & Automated Backups Runbook

> **Related:** [DEPLOYMENT.md](../../DEPLOYMENT.md) · [Launch Readiness Checklist](../strategy/launch-readiness-checklist.md) · [72h Incident Response](../compliance/incident-response-72h.md)

---

## 1. Testing Production TLS Locally (No Domain or VPS Required)

You can test full HTTPS + TLS termination + SignalR WebSocket proxying locally using Caddy's internal CA (`compose.tls.yaml`):

```bash
# 1. Generate hardened local-prod secrets (git-ignored)
./scripts/generate-prod-secrets.sh .env.prod

# 2. Boot the stack with Caddy terminating TLS on https://localhost:8443
docker compose --env-file .env.prod -f compose.yaml -f compose.tls.yaml up -d --build

# 3. Verify HTTPS health probe & security headers
curl -kI https://localhost:8443/health/ready
```

When you are ready to deploy to a real VPS/domain, set:
- `SITE_ADDRESS=app.yourdomain.com`
- `CADDY_TLS_DIRECTIVE=` *(empty — enables automatic Let's Encrypt ACME certificates)*

---

## 2. Automated MongoDB 8.0 + MinIO Backups & Restore Drill

Run a checksummed backup and an automated ephemeral `mongo:8.0` restore verification drill:

```bash
./scripts/backup-and-verify.sh --verify-restore --keep 7
```

This creates `backups/<UTC-timestamp>/`:
- `mongo-documenta.archive.gz` (`mongodump --archive --gzip`)
- `minio-data.tar.gz` (MinIO `/data` snapshot)
- `SHA256SUMS`

To schedule nightly backups on a host via `cron`:
```cron
0 3 * * * cd /opt/documentaweb && ./scripts/backup-and-verify.sh --verify-restore --keep 14 >> /var/log/documenta-backup.log 2>&1
```

---

## 3. Key Rotation & Secrets Hygiene

- **Generate fresh secrets:** `./scripts/generate-prod-secrets.sh .env.prod` (`chmod 600`, git-ignored).
- **JWT Signing Key (`Auth__Jwt__SigningKey`):** Rotate via `.env.prod` + rolling `web` restart; active refresh tokens are invalidated cleanly and users re-authenticate.
- **ES256 Gate QR Keys (`/.well-known/gate-jwks/{tid}`):** Published per-tenant via JWKS so offline garitas can cache both current and previous public keys during rotation.
- **PII Vault (`gp_subject_keys`):** Per-subject AES-256-GCM DEKs are independent of `JWT_SIGNING_KEY`; erasing a subject deletes only their DEK while preserving the SHA-256 event chain (`ADR-0035`).
