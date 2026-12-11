# ADR-0004: Chiseled Docker & Compose Deployment Strategy

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

DocumentaWeb had no containerization, environment configuration, or deployment runbook. Modern production deployments benefit from reproducible builds, minimal attack surface, container-native health probes, and clear separation between local development and hardened production environments.

## Decision

1. **Multi-stage `.NET 10` Chiseled Dockerfiles:**
   - `Documenta.Web/Dockerfile`: builds on `mcr.microsoft.com/dotnet/sdk:10.0-noble` and runs on `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` (distroless, non-root UID `1654`, HTTP port `8080`).
   - `Documenta.Console/Dockerfile`: builds on `sdk:10.0-noble` and runs on `runtime:10.0-noble-chiseled`.
   - Note on Blazor Static Web Assets: `dotnet publish` runs without `--no-restore` (while keeping the warm `dotnet restore` layer cache) so `.NET 10` resolves `Microsoft.AspNetCore.App.Internal.Assets` (`_framework/blazor.web.js`) after `.razor` sources are copied into the build context.
2. **Shell-less container healthcheck:** Because chiseled images omit `sh`, `curl`, and `wget`, `Documenta.Web` supports a built-in `--healthcheck` CLI flag (`HEALTHCHECK CMD ["dotnet", "Documenta.Web.dll", "--healthcheck"]`) that probes `GET /health/live` on loopback.
3. **Layered Docker Compose files:**
   - `compose.yaml`: Base topology (`mongo:8.0` with authentication + `mongo_data` volume + `mongosh` healthcheck, `web` with `read_only: true`, `tmpfs: [/tmp]`, `no-new-privileges:true`, and `console` under `profiles: [tools]`).
   - `compose.override.yaml`: Auto-merged local dev overrides (`Development` environment, localhost-only MongoDB port `127.0.0.1:27017` for tools and integration tests).
   - `compose.prod.yaml`: Explicit production overlay requiring env secrets, pulling immutable GHCR tags, binding `web` to `127.0.0.1:8080` behind a TLS reverse proxy, and enforcing CPU/memory limits and log rotation.
4. **CI/CD workflow template & documentation:** Document operations and backups in `DEPLOYMENT.md` and provide a multi-arch (`linux/amd64`, `linux/arm64`) GHCR GitHub Actions workflow template at `docs/docker-publish.yml.example` (kept outside `.github/workflows/` until the repository OAuth token includes the `workflow` scope).

## Alternatives Considered

- **Debian/Alpine ASP.NET runtime images with `curl` installed:** Larger image footprint and broader CVE surface area compared to Ubuntu chiseled images.
- **Kubernetes manifests / Helm chart:** Over-engineered for the current single-host / Compose deployment scale; Dockerfiles and `/health/live` + `/health/ready` probes remain directly Kubernetes-compatible if needed later.

## Consequences

### Positive
- Minimal, non-root, read-only containers with verified end-to-end startup healthchecks and fast ~25 KB build contexts (`.dockerignore`).
- Identical container artifacts across local verification and production.

### Trade-offs & Follow-ups
- `10.0-noble-chiseled` uses invariant globalization; switch to `10.0-noble-chiseled-extra` if ICU culture/time-zone data is required later.
- DataProtection keys are currently ephemeral in-memory inside the read-only container; horizontal scaling across multiple `web` replicas will require a shared key ring (e.g., MongoDB or Redis) and SignalR backplane.
