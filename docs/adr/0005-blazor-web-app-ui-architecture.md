# ADR-0005: .NET 10 Blazor Web App UI & Testing Architecture

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

The legacy `Documenta.Web` project contained zero UI files (only an empty `System.Web` project definition). Modernizing the UI required selecting a frontend stack, product scope, styling approach, authentication boundary, and UI testing strategy that fit cleanly with the `.NET 10` CQRS/Event Sourcing backend and chiseled Docker deployment.

## Decision

1. **Frontend stack — .NET 10 Blazor Web App (`InteractiveServer`):**
   - Keeps the entire solution in C# with direct reuse of `Documenta.Domain` commands, events, and read-model DTOs.
   - Delivers real-time UI updates over SignalR whenever `IDocumentReadStore.Changed` fires.
   - Avoids a separate Node.js/npm build pipeline, keeping the Docker image fast and small via `app.MapStaticAssets()`.
2. **Product scope (v1) — Document Workspace + Live Event Audit Inspector:**
   - `/` (`Home.razor`): Searchable workspace with status/tag filters, live stat counters, sample data seeder, and `+ New Document` modal.
   - `/documents/{Id}` (`DocumentDetail.razor`): Split-pane Markdown editor (with XSS-safe `MarkdownFormatter`), tag management, lifecycle commands (`Publish`, `Archive`), optimistic concurrency error recovery, live **Event Audit Timeline** with JSON payload viewer, and **Version Time-Travel Replay**.
   - `/events` (`EventStream.razor`): Live global chronological event stream across all aggregates.
   - `/status` (`Status.razor`): Storage backend indicator, live MongoDB ping, and diagnostics.
   - Expose read-only JSON endpoints (`/api/documents`, `/api/events`) alongside Blazor for programmatic access and verification.
3. **Styling — Custom CSS design system (`wwwroot/app.css`):**
   - Semantic CSS custom properties supporting persistent Light/Dark themes with zero external CDN dependencies (fully offline-capable in containers).
4. **Authentication (v1):** Deferred (no auth in v1) to focus first on core document workflows, CQRS projections, and UI quality.
5. **Component testing:** Adopt `bunit 2.10.3` (`BunitContext` / `Render<T>()`) alongside NUnit to test Blazor pages, filters, and time-travel replay without a browser, complemented by live end-to-end Docker browser verification.

## Alternatives Considered

- **React + TypeScript + Vite SPA:** Strong ecosystem, but introduces a dual-language toolchain, Node build stage in Docker, duplicated DTO/API contracts, and custom WebSocket/SignalR client wiring.
- **Razor Pages + HTMX:** Lightweight, but requires more boilerplate for rich split-pane state, live SignalR event feeds, and interactive time-travel previews.
- **MudBlazor 9.x / Fluent UI Blazor 5.x:** Good pre-built kits, but add external component dependency weight; a tailored CSS token system delivers a cleaner editorial aesthetic with zero third-party UI lock-in.

## Consequences

### Positive
- Unified C# codebase from domain aggregate through UI components and bUnit tests.
- Instant live updates across tabs via Blazor Interactive Server without polling.
- Verified zero-error interactive UI inside the chiseled `.NET 10` Docker container.

### Trade-offs & Follow-ups
- Blazor Interactive Server requires WebSocket upgrade support on production reverse proxies (documented in `DEPLOYMENT.md`).
- Adding authentication (ASP.NET Core Identity or OIDC) and multi-user authorization should be tracked in a future ADR before exposing the app publicly.
