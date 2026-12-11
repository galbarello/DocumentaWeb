---
name: cqrs-feature
description: >-
  Add or modify CQRS commands, domain events, aggregate invariants, event store queries,
  read-model projections, or time-travel replay in Documenta.Domain and Documenta.Infrastructure.
  Use whenever implementing backend domain or event-sourcing behavior.
---

# CQRS & Event Sourcing Feature Runbook

## Checklist

1. **Define Events (`Documenta.Domain/Documents/DocumentEvents.cs`)**
   - Inherit from `DocumentEvent` (`Event` base).
   - Use `init`-only properties for clean `System.Text.Json` round-trip deserialization in `MongoStore`.
   - Override `ToString()` with a concise audit-log summary.
2. **Define Commands (`Documenta.Domain/Documents/DocumentCommands.cs`)**
   - Inherit from `Command`. Include `DocumentId` and `ExpectedVersion` for all mutations on existing aggregates.
3. **Implement Invariants & Appliers (`Documenta.Domain/Documents/DocumentAggregate.cs`)**
   - Enforce domain rules with `DomainError.Named("<kebab-case-code>", ...)`.
   - Emit events via `ApplyChange(...)` and mutate state exclusively inside `private void Apply(MyEvent e)`.
   - Never mutate or delete past events; model reversals as new append-only events.
4. **Wire Handlers & Projections**
   - Register command handlers in `DocumentCommandHandlers.RegisterOn(IBus)`.
   - Update `InMemoryDocumentReadStore.ApplyCore(DocumentEvent)` and `DocumentReadModelProjector.RegisterOn(IBus)`.
   - Verify `DocumentReadModelProjector.RebuildFromStoreAsync` replays the new event identically.
5. **Add Tests (`Documenta.Tests/DocumentDomainTests.cs`)**
   - Test happy path, `DomainError.Named(...)` rejections, optimistic concurrency (`ConcurrencyException`), `DocumentTimeTravelService.ReplayToVersionAsync`, and `RebuildFromStoreAsync`.
6. **Verify**
   - Run `./scripts/checks.sh` (0 warnings, 0 errors, all tests passing).
