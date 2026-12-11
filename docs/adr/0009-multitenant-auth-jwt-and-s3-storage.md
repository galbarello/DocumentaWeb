# ADR-0009: Multi-Tenant AuthN/AuthZ (PBKDF2 + JWT Bearer + Refresh Rotation) & S3/MinIO Evidence Storage

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

Expanding DocumentaWeb into **Documenta GatePass** (a multi-tenant B2B platform where Host Companies validate contractor and machinery compliance via mobile QR scanning) requires:
1. Strict tenant and contractor-organization isolation across multiple paying Host Companies.
2. Dual authentication supporting both the Blazor Web Portal (Cookie Auth) and mobile PWAs / native apps (stateless JWT Bearer access tokens + rotating refresh tokens).
3. Production-grade password hashing (replacing plaintext dev comparisons).
4. Private, content-addressed binary evidence storage for contractor certificates (insurance PDFs, machinery inspection reports, photos) with SHA-256 integrity hashes recorded in the event stream.

## Decision

1. **Multi-Tenant Authorization Contracts (`Documenta.Domain/Tenancy/`):**
   - Introduce `HostTenant`, `SiteDefinition`, `ContractorOrganization`, `GatePassRole` (`PlatformAdmin`, `HostAdmin`, `HostComplianceReviewer`, `GateController`, `ContractorAdmin`, `ContractorWorker`, `Auditor`), `TenantActorContext`, and `TenantAuthorizationGuard`.
   - Scope every claim (`tenant_id`, `contractor_org_id`, `site_id`, `authorized_tenant`, `gatepass_role`) so a contractor organization can be invited into multiple Host Companies while preventing cross-tenant access (`DomainError.Named("tenant-forbidden", ...)`).
2. **Hardened AuthN & Rotating Refresh Tokens (`Documenta.Web/Auth/`):**
   - Implement `Pbkdf2PasswordHasher` using built-in `Rfc2898DeriveBytes.Pbkdf2` (HMAC-SHA512, 210,000 iterations, random 16-byte salt, constant-time verification).
   - Add `Microsoft.AspNetCore.Authentication.JwtBearer` (`10.0.16`) alongside Cookie Auth and expose `/api/v1/auth/token`, `/refresh`, `/revoke`, and `/me` documented via `Microsoft.AspNetCore.OpenApi` (`/openapi/v1.json`).
   - Persist only SHA-256 hashes of opaque refresh tokens (`MongoRefreshTokenStore` / `InMemoryRefreshTokenStore`) with **rotation and replay detection** (reusing an already-rotated token immediately revokes the entire token family).
   - Pin transitive `Microsoft.Bcl.Cryptography` `10.0.16` in `Directory.Packages.props` to remediate `GHSA-jhxf-6qff-p2jg`.
3. **Tenant-Isolated S3/MinIO Blob Storage (`Documenta.Infrastructure/Storage/Blobs/`):**
   - Implement `IBlobStorage` (`S3BlobStorage` on `AWSSDK.S3 4.1.4` + `InMemoryBlobStorage` fallback) enforcing allowed MIME types (`PDF`, `JPEG`, `PNG`, `WebP`), max upload size (10 MB), SHA-256 content addressing under `tenants/{tenantId}/evidence/{sha256}{ext}`, and strict storage-key prefix verification to block cross-tenant IDOR/path traversal.
   - Add `pgsty/minio:latest` (community drop-in MinIO image, since Docker Hub removed `minio/minio`) to `compose.yaml`, `compose.override.yaml`, and `compose.prod.yaml` (with `Auth__EnableDemoSignIn=false` and required `JWT_SIGNING_KEY` in production). Any S3-compatible endpoint (AWS S3, Cloudflare R2, Chainguard MinIO, SeaweedFS) can be swapped via `S3_SERVICE_URL`.

## Alternatives Considered

- **MongoDB GridFS for binary evidence:** Fewer containers initially, but couples large binary storage to the operational event-store database and complicates S3 lifecycle/WORM retention policies.
- **Opaque session tokens only (no JWT):** Works for same-origin web browsers, but adds per-request DB lookup overhead and does not cleanly support future native mobile apps or stateless API gateways.

## Consequences

### Positive
- Complete tenant isolation enforced at both the authorization policy layer and S3 storage-key prefix layer.
- Mobile-ready `/api/v1/*` JWT + refresh token rotation with automatic stolen-token family revocation and OpenAPI spec generation.
- Chiseled Docker compatibility preserved (`AWSSDK.S3 4.1.4` is 100% managed with zero native CRT dependencies).

### Trade-offs & Follow-ups
- Phase 2 will add the GatePass compliance aggregates (`ComplianceProfile`, `ContractorWorker`, `EquipmentAsset`, `ComplianceCredential`, `ClearanceEvaluator`) and persistent MongoDB tenant read models.
- Phase 3 will add per-tenant ES256 QR signing keys and `QRCoder` badge generation.
