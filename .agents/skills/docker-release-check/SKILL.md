---
name: docker-release-check
description: >-
  Verify DocumentaWeb Dockerfiles, Compose dev/prod overlays, chiseled .NET 10 Blazor
  static web assets, health probes, and MongoDB 8.0 persistence across container restarts.
  Use when modifying Dockerfiles, compose files, Program.cs startup, or static web assets.
---

# Docker & Release Verification Runbook

## Steps

1. **Validate Compose Configs**
   - Dev: `docker compose -f compose.yaml -f compose.override.yaml config --quiet`
   - Prod: `docker compose --env-file .env.example -f compose.yaml -f compose.prod.yaml config --quiet`
2. **Build & Boot Stack**
   - Run `docker compose --profile tools build`
   - Run `docker compose up -d --wait` (confirms both `mongo:8.0` and chiseled `web` `--healthcheck` pass).
3. **Verify Static Assets & Probes**
   - Confirm `curl -fsS http://127.0.0.1:8080/health/ready` returns `{"status":"Healthy","storage":"MongoDB",...}`.
   - Confirm `curl -sI http://127.0.0.1:8080/_framework/blazor.web.js` returns `HTTP/1.1 200 OK`.
   - Confirm `docker compose --profile tools run --rm console` runs cleanly.
4. **Verify MongoDB Integration & Restart Persistence**
   - Run `DOCUMENTA_MONGODB_URI="mongodb://documenta:dev-only-password@127.0.0.1:27017/?authSource=admin" dotnet test Documenta.slnx --configuration Release --filter "Category=Integration"`.
   - Seed or write a document, run `docker compose restart web`, and confirm `GET /api/documents` rehydrates persisted documents from MongoDB.
5. **Cleanup**
   - Tear down test containers and volumes: `docker compose down -v`.
