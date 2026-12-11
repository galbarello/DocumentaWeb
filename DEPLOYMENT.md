# DocumentaWeb — Docker Deployment Strategy

## 1. Architecture Overview

```mermaid
flowchart LR
    Client["Client (HTTPS)"] --> Proxy["Reverse Proxy / TLS Terminator\n(Caddy / Nginx / Traefik)"]
    Proxy -->|"127.0.0.1:8080"| Web["Documenta.Web\n(.NET 10 Chiseled, non-root)"]
    Web -->|"documenta-net (internal)"| Mongo["MongoDB 8.0\n(Authenticated)"]
    Mongo --- Vol[("mongo_data\nPersistent Volume")]
    Console["Documenta.Console\n(profile: tools)"] -.->|"on-demand"| Mongo
```

### Design Principles
- **Minimal, distroless, non-root containers:** Both [Documenta.Web/Dockerfile](Documenta.Web/Dockerfile) and [Documenta.Console/Dockerfile](Documenta.Console/Dockerfile) use multi-stage builds targeting `mcr.microsoft.com/dotnet/*:10.0-noble-chiseled` (UID `1654`, no shell, no package manager).
- **Zero-dependency healthchecks:** Because chiseled images omit `curl`/`wget`, `Documenta.Web` ships with a built-in `--healthcheck` CLI probe that queries `GET /health/live` over loopback and returns exit code `0`/`1`.
- **Automatic schema/index readiness:** On startup, `MongoIndexInitializer` ensures the unique `(AggregateId, Version)` index exists in MongoDB before serving writes.
- **Hardened runtime defaults:** Containers run with `read_only: true`, `no-new-privileges:true`, isolated bridge networking (`documenta-net`), and log rotation in production.
- **Note on globalization:** `10.0-noble-chiseled` runs in invariant globalization mode. If culture-specific formatting or ICU time zones are needed later, switch the final stage image to `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra`.

---

## 2. Local Development

1. Copy `.env.example` to `.env` (optional for local dev; defaults are provided in `compose.yaml`):
   ```bash
   cp .env.example .env
   ```
2. Build and start the stack (auto-merges `compose.yaml` + `compose.override.yaml`):
   ```bash
   docker compose up --build
   ```
3. Verify endpoints:
   - Service info: `curl http://localhost:8080/`
   - Liveness probe: `curl http://localhost:8080/health/live`
   - Readiness probe (pings MongoDB): `curl http://localhost:8080/health/ready`
4. Run the on-demand console tool container:
   ```bash
   docker compose --profile tools run --rm console
   ```

### Running MongoDB Integration Tests Locally

With `docker compose up -d mongo` running (`compose.override.yaml` binds MongoDB to `127.0.0.1:27017`):

```bash
DOCUMENTA_MONGODB_URI="mongodb://documenta:dev-only-password@127.0.0.1:27017/?authSource=admin" \
  dotnet test Documenta.slnx --filter "Category=Integration"
```

---

## 3. CI/CD Image Publishing

A ready-to-use GitHub Actions workflow template is provided at [docs/docker-publish.yml.example](docs/docker-publish.yml.example). To enable it, copy it to `.github/workflows/docker-publish.yml` (requires a GitHub token/SSH key with `workflow` permissions):

1. **Pull Requests:** Restores, builds in `Release` (`TreatWarningsAsErrors`), runs the NUnit suite, and verifies multi-arch (`linux/amd64`, `linux/arm64`) Docker builds without pushing.
2. **Default Branch (`master`/`main`) & SemVer Tags (`v*.*.*`):** Publishes immutable images to GitHub Container Registry (`ghcr.io/<owner>/documenta-web` and `ghcr.io/<owner>/documenta-console`) tagged with `sha-<commit>`, semantic version (`v1.2.3`, `1.2`), and `latest`.

---

## 4. Production Deployment

### Prerequisites on Target Host
- Docker Engine + Docker Compose v2
- Reverse proxy terminating TLS (e.g., Caddy, Nginx, or Traefik) forwarding HTTPS traffic (including WebSocket upgrade headers for Blazor Interactive Server / SignalR) to `127.0.0.1:8080`
- Authenticated access to GHCR (`docker login ghcr.io`)

### Deploy / Upgrade Steps
1. Create a production `.env` file on the host (restricted with `chmod 600 .env`) setting strong credentials and an **immutable release tag** (never rely on `:latest` in production):
   ```dotenv
   IMAGE_REGISTRY=ghcr.io/galbarello
   IMAGE_TAG=v1.0.0
   WEB_PORT=8080
   MONGO_ROOT_USER=documenta_prod
   MONGO_ROOT_PASSWORD=<strong-random-secret>
   MONGO_DB_NAME=documenta
   ```
2. Pull and deploy using the production compose override (note: explicitly pass both files so `compose.override.yaml` is **not** loaded):
   ```bash
   docker compose -f compose.yaml -f compose.prod.yaml pull
   docker compose -f compose.yaml -f compose.prod.yaml up -d
   ```
3. Verify readiness:
   ```bash
   docker compose -f compose.yaml -f compose.prod.yaml ps
   curl -fsS http://127.0.0.1:8080/health/ready
   ```

### Rollback
Change `IMAGE_TAG` in `.env` back to the previous known-good tag (e.g., `sha-<prev>` or `v0.9.0`) and re-run:
```bash
docker compose -f compose.yaml -f compose.prod.yaml up -d web
```

### Backups (MongoDB Event Store)
Run periodic logical snapshots from the `mongo` container:
```bash
docker compose -f compose.yaml -f compose.prod.yaml exec -T mongo \
  mongodump --username "$MONGO_ROOT_USER" --password "$MONGO_ROOT_PASSWORD" \
  --authenticationDatabase admin --db "$MONGO_DB_NAME" --archive --gzip \
  > "backup-$(date +%Y%m%d-%H%M%S).archive.gz"
```
