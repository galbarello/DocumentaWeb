# ADR-0014: OpenTelemetry Instrumentation & Grafana LGTM Observability Stack

- **Status:** Accepted
- **Date:** 2026-12-12
- **Deciders:** DocumentaWeb Engineering

## Context

**DocumentaWeb** (`.NET 10 LTS`, CQRS/Event Sourcing, MongoDB 8.0, MinIO S3, chiseled Docker) runs business-critical site-access compliance checks, signed QR validations, offline sync reconciliations, and proactive expiry sweeps. Operating the platform reliably in production requires full three-pillar observability (**metrics**, **distributed traces**, and **structured logs**) with request correlation, security anomaly alerting, and zero vendor lock-in.

## Decision

1. **Zero-Dependency Domain & Infrastructure Telemetry (`Documenta.Infrastructure/Observability/DocumentaTelemetry.cs`):**
   - Use `.NET 10`'s built-in `System.Diagnostics.ActivitySource("Documenta.GatePass")` and `System.Diagnostics.Metrics.Meter("Documenta.GatePass")` inside `Documenta.Infrastructure` and `Documenta.Domain` with zero external NuGet dependencies.
   - Instrument CQRS commands (`cqrs.command`), event store saves and SHA-256 chain verifications (`eventstore.save`, `eventstore.verify_chain`, `documenta.events.appended`), clearance evaluations (`gatepass.clearance.evaluate`, `documenta.clearance.evaluations`), credential transitions (`documenta.credentials.transitions`), online & offline gate scans (`gatepass.gate.scan`, `gatepass.gate.sync`, `documenta.gate.scans`, `documenta.gate.scan.duration`), expiry sweeps (`gatepass.expiry.sweep`, `documenta.expiry.alerts.active`), and security denials (`documenta.security.denied`).

2. **OpenTelemetry OTLP Wiring & Structured JSON Logging (`Documenta.Web/Observability/ObservabilityExtensions.cs`):**
   - Add centralized OpenTelemetry `1.21.0` packages (`OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, `OpenTelemetry.Instrumentation.AspNetCore`, `OpenTelemetry.Instrumentation.Http`, `OpenTelemetry.Instrumentation.Runtime`) plus `MongoDB.Driver.Core.Extensions.DiagnosticSources` (`3.0.0`) for per-query MongoDB trace spans.
   - Use native `.NET 10` `ILogger` + JSON Console (`AddJsonConsole` in Production) + OpenTelemetry OTLP log exporter (zero extra Serilog transitive dependency surface under NuGet Audit), paired with `UseDocumentaRequestCorrelation()` middleware stamping `X-Correlation-Id`, `X-Trace-Id`, and structured scopes (`TenantId`, `ActorId`, `ContractorOrgId`).
   - Only enable OTLP exporters when `OTEL_EXPORTER_OTLP_ENDPOINT` (or `Observability:OtlpEndpoint`) is configured, ensuring standalone runs and tests operate cleanly without a collector.

3. **Opt-In Open-Source Observability Stack (`compose.observability.yaml`):**
   - Provide an opt-in Docker Compose overlay running **OpenTelemetry Collector Contrib** (`0.123.0`), **Prometheus** (`v3.2.1`, with GatePass security/latency alert rules and MinIO cluster scraping), **Grafana Loki** (`3.4.2`, native OTLP log ingestion), **Grafana Tempo** (`2.7.2`, distributed trace search), and **Grafana** (`11.6.0`) with pre-provisioned datasources (Trace ↔ Log ↔ Metric correlation) and the **Documenta GatePass — Operations & Security** dashboard under `observability/`.

## Alternatives Considered

- **Serilog + Seq:** Strong developer ergonomics, but adds additional transitive dependencies and lacks native three-pillar distributed tracing + Prometheus alerting out of the box compared to OpenTelemetry + Grafana LGTM.
- **Baking observability containers into base `compose.yaml`:** Rejected to keep the core application footprint minimal for quick local tests; an explicit overlay (`compose.observability.yaml`) keeps both modes clean and composable.

## Consequences

- Operators can start the entire observability suite with one command (`docker compose -f compose.yaml -f compose.override.yaml -f compose.observability.yaml up -d`) and immediately open pre-provisioned dashboards on `http://localhost:3000`.
- Because all telemetry speaks standard OTLP, enterprises can point `OTEL_EXPORTER_OTLP_ENDPOINT` at any existing collector or SaaS APM without modifying application code.
- `scripts/checks.sh` validates `compose.observability.yaml` alongside the dev and prod overlays on every commit.
