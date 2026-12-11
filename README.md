# DocumentaWeb

An event-sourced **Document Workspace & CQRS Audit Inspector** built on **.NET 10 LTS**, **Blazor Web App**, and **MongoDB 8.0**.

> The original 2013 `.NET Framework 4.0` / MonoDevelop codebase is archived on the `net40` branch.

## Quick Start

### Run with Docker Compose (Recommended — includes MongoDB 8.0)
```bash
docker compose up --build
```
Open `http://localhost:8080` to use the Blazor Workspace, Event Audit Timeline, and Version Time-Travel Replay.

### Run Locally with .NET 10 SDK (In-Memory Event Store)
```bash
dotnet run --project Documenta.Web
```

### Run Unit & Blazor Component Tests
```bash
dotnet test Documenta.slnx --configuration Release
```

## Documentation

- **Multi-Agent Factory Guide:** [AGENTS.md](AGENTS.md) (`.agents/` skills, hooks, and specialist roles)
- **Product Requirements & Market Analysis (PRD):** [docs/PRD.md](docs/PRD.md)
- **Architecture Decision Records (ADRs):** [docs/adr/README.md](docs/adr/README.md)
- **Docker Deployment & Operations Guide:** [DEPLOYMENT.md](DEPLOYMENT.md)
- **CI/CD Workflow Template:** [docs/docker-publish.yml.example](docs/docker-publish.yml.example)
