# Product Requirements Document (PRD): DocumentaWeb

- **Document Version:** 1.0
- **Date:** 2026-12-11
- **Status:** Draft — Grounded in `feat/blazor-ui` (`.NET 10 LTS` + Blazor Web App + MongoDB 8.0)
- **Related Docs:** [README.md](../README.md) · [DEPLOYMENT.md](../DEPLOYMENT.md) · [Architecture Decision Records](adr/README.md)

---

## 1. Executive Summary & Product Vision

**DocumentaWeb** is a self-hosted, **event-sourced document control and SOP platform** built on `.NET 10 LTS`, Blazor Web App, and MongoDB 8.0.

Unlike conventional wikis that overwrite mutable database rows and bolt on history as an afterthought, DocumentaWeb captures every document lifecycle change (`Created`, `Renamed`, `ContentUpdated`, `TagAdded`, `TagRemoved`, `Published`, `Archived`) as an **immutable, ordered domain event** enforced by optimistic concurrency. This gives engineering, operations, and compliance teams Notion-grade Markdown ergonomics paired with **verifiable audit trails** and **point-in-time Time-Travel Replay** — packaged in a minimal, air-gap-ready chiseled Docker container.

> **Vision Statement:** Make audit-grade, tamper-evident document control as fast, lightweight, and enjoyable to use as a modern developer wiki.

---

## 2. Market Comparison & Competitive Landscape

DocumentaWeb sits at the intersection of three adjacent software markets: **Team Wikis / Knowledge Bases**, **Self-Hosted Document Management Systems (DMS/ECM)**, and **Compliance / GRC Policy Management**.

### 2.1 Competitive Feature & Pricing Matrix (2026)

| Product | Category | Hosting & Footprint | Pricing (2026) | Audit Trail & Version Model | Authoring UX | Key Limitation / Gap |
|---|---|---|---|---|---|---|
| **Notion** | Cloud Workspace / Wiki | Cloud SaaS only | Free / \$10–\$20+/seat/mo | Mutable pages; 30-day history on Plus, 90-day on Business | Best-in-class blocks + AI | No self-hosting; history expires on lower tiers; weak formal lifecycle control |
| **Atlassian Confluence** | Enterprise Wiki | Cloud SaaS / Data Center | Free (≤10) / ~\$5.40–\$14.10+/seat/mo | Page revisions & audit logs (Enterprise tier) | Rich text, Jira-native | Seat tax + enterprise governance gated to expensive tiers; heavy for standalone use |
| **GitBook** | Technical / API Docs | Cloud SaaS + Git sync | \$65–\$249/site/mo + \$12/seat/mo | Git-backed commits (when synced) | Great developer docs + API specs | Dual site + seat pricing; cloud-only; designed for public docs, not internal compliance |
| **Outline** | Self-Hosted Team Wiki | Docker (Node + Postgres + Redis) or Cloud | Self-hosted BSL 1.1 / ~\$10/seat/mo Cloud | Page revision history; basic activity log | Blazing-fast Markdown | Mutable CRUD wiki; strict SAML/enterprise compliance features commercially gated |
| **Docmost** | Self-Hosted Wiki | Docker (Node + Postgres + Redis) | AGPL Core / \$6+/seat/mo Business / Custom Enterprise | Revision history; advanced audit logs & air-gap gated to Enterprise | Collaborative blocks + diagrams | Audit logs and air-gap compliance behind paid Enterprise tier; mutable state |
| **BookStack** | Self-Hosted Wiki | Lightweight PHP/Laravel + MySQL | Free (MIT) | Basic page revisions & activity log | Clean Shelf/Book/Page hierarchy | No formal document approval lifecycle, record locking, or immutable event stream |
| **Paperless-ngx** | Self-Hosted Scan Archive | Lightweight Docker (Python + Redis) | Free (GPL-3.0) | Basic created/modified timestamps only | PDF/OCR ingestion (no authoring) | Not a document editor; lacks compliance-grade access/change audit trails |
| **Mayan EDMS / Alfresco** | Self-Hosted EDMS / ECM | Heavy (Django+Celery+Redis or Java+Solr+PG) | Free Community / High Enterprise licensing | Comprehensive event/audit logs & formal workflows | Legacy enterprise file-centric UI | Heavy operational footprint, steep setup complexity, poor Markdown/SOP authoring UX |
| **Vanta / Drata / Secureframe** | Compliance / GRC SaaS | Cloud SaaS only | ~\$10k–\$50k+/yr | Policy approval, employee sign-off, control mapping | Basic policy templates | Expensive GRC suites; poor day-to-day engineering wiki/runbook authoring experience |
| **DocumentaWeb** *(Current + Target)* | **Event-Sourced Document Control & SOP Workspace** | **Ultra-light `.NET 10` chiseled Docker + MongoDB 8.0** | **Self-hosted / Open Source** | **Native append-only Event Sourcing + optimistic concurrency + Time-Travel Replay** | **Clean Markdown + Live Split-Pane Audit Inspector** | **Early v0.1: needs Auth/RBAC, cryptographic hash chaining, approval workflows, and diff/export** |

### 2.2 Market Positioning Map

```mermaid
quadrantChart
    title Document Tools Positioning (Authoring UX vs. Audit Rigor)
    x-axis "Lightweight / Mutable History" --> "Immutable / Compliance-Grade Audit"
    y-axis "Heavy / File-Centric UI" --> "Modern / Fast Authoring UX"
    quadrant-1 "Target Sweet Spot (DocumentaWeb)"
    quadrant-2 "Modern Wikis (Notion, Outline, Docmost)"
    quadrant-3 "Scan Archives (Paperless-ngx)"
    quadrant-4 "Legacy ECM & GRC (Mayan, Alfresco, Vanta)"
    "Notion": [0.30, 0.92]
    "Outline": [0.25, 0.85]
    "Docmost": [0.35, 0.82]
    "Confluence": [0.48, 0.62]
    "BookStack": [0.22, 0.65]
    "Paperless-ngx": [0.20, 0.30]
    "Mayan EDMS": [0.78, 0.25]
    "Alfresco": [0.85, 0.18]
    "Vanta / Drata": [0.88, 0.42]
    "DocumentaWeb": [0.82, 0.78]
```

---

## 3. Product-Market Fit (PMF) Analysis

### 3.1 The Underserved Gap
Teams pursuing **SOC 2, ISO 27001:2022 (Clause 7.5 — Documented Information), HIPAA, or internal operational governance** face a frustrating split:
1. Engineers refuse to write SOPs, ADRs, incident runbooks, and security policies inside clunky ECM/GRC tools (Mayan, Alfresco, SharePoint, Drata policy editors).
2. Auditors increasingly reject mutable wikis (Notion, BookStack, Google Docs) because modification logs can be altered, older versions expire on cheaper plans, and there is no deterministic proof of *what a policy looked like on date X* or *whether it was formally approved before issuance*.
3. Self-hosted privacy-conscious and air-gapped teams (fintech, defense, healthcare, European SMEs) cannot put internal runbooks and security policies into multi-tenant US SaaS clouds.

### 3.2 Target Segments & Ideal Customer Profile (ICP)

| Priority | Segment | Primary Personas | Core Pain Point | Why DocumentaWeb Fits |
|---|---|---|---|---|
| **Primary (Beachhead)** | **Security-conscious & regulated engineering teams (20–500 staff)** preparing for SOC 2 / ISO 27001 | Head of Engineering, Security/GRC Lead, Platform Engineer | Policies/ADRs/runbooks live in Notion or Git; auditors demand immutable history, approvals, and proof of version state | Native event sourcing + point-in-time Time-Travel Replay + self-hosted chiseled Docker + Markdown authoring |
| **Secondary** | **Air-gapped / sovereign IT & DevOps organizations** (fintech, gov, healthcare, industrial) | Infrastructure Architect, Compliance Officer | Cannot use cloud SaaS; Mayan/Alfresco are too heavy to operate | Zero external CDN dependencies, single chiseled `.NET 10` container + MongoDB, low RAM footprint |
| **Tertiary** | **.NET / CQRS developer teams** wanting an extensible internal documentation & audit hub | .NET Staff Engineer, Solutions Architect | Existing self-hosted wikis are PHP/Node/Python/Java; hard to extend in a `.NET` shop | Clean `.NET 10` + Blazor + CQRS/ES codebase with 100% C# extensibility |

### 3.3 Unfair Architectural Advantages (Derived from Codebase)
1. **True Event Sourcing from Day 1:** Every mutation passes through `DocumentAggregate` and appends a versioned JSON event to `MongoStore` with database-enforced unique `(AggregateId, Version)` concurrency — audit trails are not an add-on; they *are* the database.
2. **Deterministic Time-Travel Replay:** `DocumentTimeTravelService.ReplayToVersionAsync` reconstructs any document's exact historical state (title, content, tags, status) at any version $v_N$ on demand.
3. **Zero-Bloat Air-Gap-Ready Operations:** Multi-stage `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` image (no shell, no Node.js, read-only root filesystem, built-in `--healthcheck`, zero external CSS/font CDNs).
4. **Real-Time Live Projections:** Blazor Interactive Server + `IDocumentReadStore.Changed` pushes event updates live across connected clients with zero polling.

---

## 4. Current Capabilities Baseline (Derived from Codebase)

Every capability below is verified and implemented in the current repository:

| Area | Implemented Capability | Codebase Source |
|---|---|---|
| **Core CQRS / ES Engine** | Async `IBus`/`ISender`/`IPublisher`, thread-safe `InMemoryBus`, `AggregateRoot` with cached reflection `Apply` + version tracking, `Repository<T>`, `DomainError.Named`, `ConcurrencyException` | [Documenta.Infrastructure](../Documenta.Infrastructure) |
| **Event Persistence** | `MongoStore` (`MongoDB.Driver 3.14.1`) with JSON `StoredEventDocument`, unique index `ux_aggregate_version`, `PingAsync`, `GetAllEventsAsync`; `InMemoryEventStore` fallback | [MongoStore.cs](../Documenta.Infrastructure/Storage/MongoStore.cs), [InMemoryEventStore.cs](../Documenta.Infrastructure/Storage/InMemoryEventStore.cs) |
| **Document Domain** | `DocumentAggregate` with `Draft` → `Published` → `Archived` lifecycle, immutable-once-archived guard, 7 commands, 7 domain events, `DocumentCommandHandlers` | [DocumentAggregate.cs](../Documenta.Domain/Documents/DocumentAggregate.cs), [DocumentCommands.cs](../Documenta.Domain/Documents/DocumentCommands.cs), [DocumentEvents.cs](../Documenta.Domain/Documents/DocumentEvents.cs) |
| **Read Models & Replay** | `InMemoryDocumentReadStore`, `DocumentReadModelProjector`, `DocumentProjectionInitializer` (startup catch-up), `DocumentTimeTravelService` | [DocumentReadModels.cs](../Documenta.Domain/ReadModels/DocumentReadModels.cs), [DocumentTimeTravelService.cs](../Documenta.Domain/ReadModels/DocumentTimeTravelService.cs) |
| **Blazor Web UI** | Workspace (`/`), Split-pane Editor + Markdown Preview + Tag Manager + Event Audit Timeline + Time-Travel Replay (`/documents/{Id}`), Global Event Stream (`/events`), System Health (`/status`), Light/Dark custom CSS | [Documenta.Web/Components](../Documenta.Web/Components), [app.css](../Documenta.Web/wwwroot/app.css) |
| **HTTP API & Probes** | `/api/documents`, `/api/documents/{id}`, `/api/documents/{id}/events`, `/api/events`, `/health/live`, `/health/ready`, `--healthcheck` CLI probe | [Program.cs](../Documenta.Web/Program.cs) |
| **Container & DevOps** | Chiseled `.NET 10` Dockerfiles, dev/prod Docker Compose overlays (`mongo:8.0`), GHCR multi-arch workflow template, deployment runbook, ADRs | [compose.yaml](../compose.yaml), [DEPLOYMENT.md](../DEPLOYMENT.md), [docs/adr](adr/README.md) |
| **Quality Assurance** | 19 automated NUnit + bUnit 2.10.3 + CompareNETObjects tests, `[Category("Integration")]` MongoDB test, `TreatWarningsAsErrors` + NuGet audit | [Documenta.Tests](../Documenta.Tests) |

---

## 5. Features Derived Directly from the Codebase & PMF Gaps

Each proposed feature below maps directly to an architectural affordance or explicit gap identified in the current codebase and [ADRs](adr/README.md).

### P0 — Compliance & Multi-User Readiness (Required for First Production Adopters)

#### F1. Actor Attribution, Authentication & RBAC
- **Codebase Gap:** `DocumentEvent` currently stores `DocumentId`, `Version`, and `OccurredAtUtc`, but **no actor identity**; `Documenta.Web` has no auth ([ADR-0005](adr/0005-blazor-web-app-ui-architecture.md)).
- **Requirements:**
  - Add `ActorId`, `ActorDisplayName`, and optional `ChangeReason` metadata to `DocumentEvent` and `StoredEventDocument`.
  - Integrate ASP.NET Core OIDC/OAuth2 (Keycloak, Entra ID, Google, Authentik) + optional local cookie auth for air-gapped teams.
  - Define roles: `Viewer` (read + audit inspect), `Editor` (draft/edit/tag), `Approver` (publish/archive), `Auditor` (read-only + export packages), `Admin`.
- **Acceptance Criteria:** Every persisted event in MongoDB and every row in `/events` attributes the authenticated actor; unauthorized commands throw an authorization error before touching `DocumentAggregate`.

#### F2. Cryptographic Tamper-Evident Hash Chaining
- **Codebase Affordance:** `MongoStore` already appends ordered `(AggregateId, Version)` documents with deterministic JSON `Payload` ([MongoStore.cs](../Documenta.Infrastructure/Storage/MongoStore.cs)).
- **Requirements:**
  - Add `PreviousHash` and `EventHash` (`SHA-256(PreviousHash + AggregateId + Version + EventType + Payload + TimestampUtc)`) to `StoredEventDocument`.
  - Add `VerifyIntegrityAsync()` to `IEventStore` / `MongoStore`, surfaced in `/status` UI ("Verify Audit Chain") and in `Documenta.Console` (`documenta verify-chain`) as a CLI audit tool.
- **Acceptance Criteria:** Modifying any field directly in MongoDB causes `VerifyIntegrityAsync()` to flag the exact compromised `AggregateId` and `Version`.

#### F3. Visual Version Diff & Non-Destructive Restore
- **Codebase Affordance:** `DocumentTimeTravelService` already replays any historical version $v_N$, and `CompareNETObjects` is already referenced in the solution.
- **Requirements:**
  - Add a **Compare Versions (`vA` ↔ `vB`)** view inside `DocumentDetail.razor` showing line-by-line Markdown additions/deletions and metadata diffs (title, tags, status).
  - Add `RestoreDocumentVersionCommand` → emits `DocumentRestoredEvent(RestoredFromVersion, Title, Content)` (append-only, never mutating or deleting prior events!).
- **Acceptance Criteria:** Users can diff any two historical versions and restore an older snapshot as a new version $v_{latest+1}$ while preserving 100% of intermediate history.

#### F4. Formal Review & Approval Lifecycle (ISO 27001 Clause 7.5)
- **Codebase Affordance:** `DocumentAggregate` already enforces state transitions via `DomainError.Named(...)` ([DocumentAggregate.cs](../Documenta.Domain/Documents/DocumentAggregate.cs)).
- **Requirements:**
  - Extend `DocumentStatus` with `InReview` (`Draft` → `InReview` → `Published` → `Archived`, plus `ChangesRequested` back to `Draft`).
  - Add `SubmitForReviewCommand`, `ApproveAndPublishCommand`, `RequestChangesCommand`, and `ReviewCycleDays` / `NextReviewDueUtc` metadata to surface expiring policies.
  - Enforce four-eyes rule (configurable): author cannot self-approve their own policy submission.
- **Acceptance Criteria:** Published documents carry an immutable approval event linking reviewer identity, timestamp, and review due date; overdue documents highlight in the Workspace filter.

---

### P1 — Enterprise Scale, Audit Portability & Integrations

#### F5. Auditor Export Bundles & Read-Only Verification Packages
- **Codebase Affordance:** `DocumentTimeTravelService` + `IDocumentReadStore.GetAuditEventsForDocument` + `MarkdownFormatter`.
- **Requirements:**
  - Export a signed/checksummed **Audit Package (`.zip`)** per document or per tag/collection (e.g., `#soc2` or `#iso27001`) containing: rendered Markdown/HTML/PDF snapshot, raw `events.json` stream, and `manifest.sha256` verification file.
  - Support time-boxed read-only auditor tokens scoped to specific tags or date ranges.

#### F6. Policy Read-Acknowledgement Tracking
- **Requirements:**
  - Add `AcknowledgeDocumentCommand` → `DocumentAcknowledgedEvent(DocumentId, AcknowledgedVersion, ActorId, AcknowledgedAtUtc)`.
  - Display acknowledgement coverage (e.g., "42 / 45 engineers acknowledged v4") and re-prompt automatically when a new published version supersedes the previously acknowledged version.

#### F7. Persistent MongoDB Read Models, Full-Text Search & Snapshots
- **Codebase Gap:** Noted in [ADR-0002](adr/0002-cqrs-event-sourcing-modernization.md) — `InMemoryDocumentReadStore` replays all events into RAM at startup and limits horizontal scaling.
- **Requirements:**
  - Add `MongoDocumentReadStore` projecting into a `documents_view` MongoDB collection with MongoDB text indexes (`Title`, `Content`, `Tags`) and pagination.
  - Add aggregate snapshotting (every $N$ events, e.g. 50) for long-lived streams.
  - Add an explicit **Event Type Registry & Upcaster** replacing `AssemblyQualifiedName` in `MongoStore` ([ADR-0003](adr/0003-mongodb-event-store-persistence.md)) so events remain readable across future namespace/class refactors.

#### F8. Command REST API, OpenAPI & Event Webhooks (Outbox)
- **Codebase Affordance:** `Program.cs` already exposes read-only `/api/documents` and `/api/events`; `IPublisher` already broadcasts every saved event.
- **Requirements:**
  - Add authenticated write endpoints (`POST /api/documents`, `PUT /api/documents/{id}/content`, `POST /api/documents/{id}/publish`) with OpenAPI specification (`Microsoft.AspNetCore.OpenApi`).
  - Add HMAC-signed outbound webhooks subscribed to `IPublisher` (notify Slack, Teams, Jira, or CI pipelines when a runbook or policy is published/archived).

---

### P2 — Ecosystem & Differentiation

#### F9. Binary Evidence Attachments (S3 / MinIO / GridFS)
- Attach supporting evidence files (architecture diagrams, pen-test reports, signed PDFs) to documents by storing immutable content-addressed SHA-256 digests in a `DocumentAttachmentAddedEvent`.

#### F10. AI / MCP Server Integration (Read-Only Grounded Knowledge & Audit Q&A)
- Expose an optional **Model Context Protocol (MCP)** endpoint backed directly by `IDocumentReadStore` and `DocumentTimeTravelService`, enabling engineering and compliance teams to ask AI assistants questions like *"What changed in our Incident Response Policy between Q1 and Q3?"* with exact event-version citations — while keeping 100% of data self-hosted.

#### F11. `Documenta.Console` Operational CLI Suite
- **Codebase Affordance:** [Documenta.Console](../Documenta.Console/Program.cs) is currently a minimal placeholder packaged as a `tools` profile container in [compose.yaml](../compose.yaml).
- **Requirements:** Turn it into a real ops CLI: `verify-chain`, `rebuild-projections`, `export-audit`, and `seed-demo`.

---

## 6. Non-Functional Requirements (NFRs)

| Category | Target Requirement |
|---|---|
| **Security & Integrity** | Non-root read-only chiseled containers; TLS termination at reverse proxy; zero external CDN calls (air-gap compatible); SHA-256 tamper detection on event streams; XSS-safe Markdown rendering (`MarkdownFormatter`). |
| **Performance** | Document Workspace list query < 50 ms (p95) up to 10,000 documents; Time-Travel Replay < 100 ms for streams up to 500 events; Docker image size < 150 MB. |
| **Reliability & Data Durability** | Database-enforced optimistic concurrency (`ux_aggregate_version`); zero event loss on container restart (verified via `DocumentProjectionInitializer` / MongoDB persistence); documented `mongodump` backup/restore RPO/RTO. |
| **Operability** | Native `/health/live` and `/health/ready` probes; built-in `--healthcheck` CLI probe; structured JSON logging with rotation in `compose.prod.yaml`. |
| **Horizontal Scalability (P1)** | Externalized DataProtection key ring (MongoDB/Redis), persistent `MongoDocumentReadStore`, and SignalR/event backplane for multi-replica deployments ([ADR-0004](adr/0004-docker-chiseled-deployment-strategy.md)). |

---

## 7. Phased Release Roadmap

| Release | Theme | Key Deliverables |
|---|---|---|
| **v0.1 (Done)** | **Foundation & Event-Sourced MVP** | `.NET 10 LTS`, `Documenta.Infrastructure`, `Documenta.Domain`, Blazor Web App (Workspace, Editor, Event Audit, Time-Travel), MongoDB 8.0 `MongoStore`, chiseled Docker Compose, ADRs, 19 automated tests. |
| **v0.2 (Done — P0)** | **Audit-Ready Multi-User Control** | Cookie/OIDC-ready Auth + RBAC + Actor attribution (`F1`), SHA-256 event hash-chaining + CLI verifier (`F2`, `F11`), Side-by-side Version Diff & non-destructive Restore (`F3`), Review/Approval workflow with four-eyes enforcement (`F4`). |
| **v0.3 (P1)** | **Scale & Compliance Portability** | Auditor ZIP/PDF export bundles (`F5`), Policy Acknowledgement tracking (`F6`), Persistent MongoDB read models + text search + Event Type Registry (`F7`), Write REST/OpenAPI + Webhooks (`F8`). |
| **v1.0 (P2)** | **Enterprise Ecosystem** | S3/MinIO SHA-256 evidence attachments (`F9`), Self-hosted MCP server for cited policy/audit Q&A (`F10`), multi-replica Redis/MongoDB SignalR & DataProtection support. |

---

## 8. Success Metrics & KPIs

### Product Adoption & PMF Metrics
- **Time-to-First-Deployment:** < 3 minutes from `git clone` to healthy UI + MongoDB (`docker compose up`).
- **Audit Prep Acceleration:** Reduce time to assemble versioned policy evidence for a SOC 2 / ISO 27001 request from days to < 5 minutes via Auditor Export Bundles.
- **Weekly Active Editors & Readers:** % of engineering/compliance team authoring SOPs/ADRs directly in DocumentaWeb vs. drifting back to external docs.

### Technical & Trust Metrics
- **Audit Chain Integrity:** 100% pass rate on scheduled `documenta verify-chain` checks with 0 unattributed mutations.
- **Zero-Regression Quality Gate:** 100% CI pass rate (`TreatWarningsAsErrors`, NuGet vulnerability audit, unit + bUnit + MongoDB integration tests).
- **Review Freshness:** > 90% of `Published` policies within their configured `ReviewCycleDays` window.

---

## 9. Key Risks & Mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| **Schema evolution breaks old events** | Cannot deserialize historical events after refactoring domain classes | Implement Explicit Event Type Registry & upcasters (`F7`, [ADR-0003](adr/0003-mongodb-event-store-persistence.md)) before v1.0. |
| **Startup replay slowdown on large stores** | Slow container boot times once events exceed 100k+ | Transition to persistent `MongoDocumentReadStore` + checkpoint tracking (`F7`). |
| **Competing on generic wiki features** | Losing to Notion/Outline/Docmost on blocks, whiteboards, or Kanban | Stay laser-focused on the **compliance + event-sourced audit + time-travel + lightweight self-hosted** wedge instead of building a generic Notion clone. |
| **Enterprise auth friction** | Self-hosted teams reject tools without SSO | Ship standard OIDC (Keycloak/Entra/Okta/Google) cleanly in v0.2 (`F1`) without paywalling basic SSO. |
