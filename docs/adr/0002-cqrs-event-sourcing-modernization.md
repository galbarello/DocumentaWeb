# ADR-0002: Modernize CQRS & Event Sourcing Architecture

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

The legacy `Documenta.Infraestructure` library contained a SimpleCQRS-style skeleton with several correctness and maintainability issues:
- Misspelled project/namespace name (`Infraestructure`).
- Synchronous-only `IBus`, `IEventStore`, and `IRepository<T>` contracts incompatible with modern async drivers (`MongoDB.Driver` 3.x) and ASP.NET Core.
- Unsynchronized `Dictionary` in `InMemoryBus` relying on runtime expression-tree compilation (`DelegateAdjuster`).
- `AggregateRoot` used `((dynamic)this).Apply(@event)` (blocking `private` handlers and requiring DLR overhead) and never incremented `Version`.
- `Repository<T>.Save` accepted `AggregateRoot` instead of `T` and never called `MarkChangesAsCommitted()`.
- Obsolete `[Serializable]` and `SerializationInfo` constructor on `Command`, `Event`, and `DomainError` (`SYSLIB0051`).
- No domain aggregate or read-model layer existed yet.

## Decision

1. **Rename `Documenta.Infraestructure` → `Documenta.Infrastructure`** and rename `Message` → `IMessage`.
2. **Async-first contracts:** Convert `ISender.SendAsync`, `IPublisher.PublishAsync`, `IEventStore`, and `IRepository<T>` to `Task`-returning methods accepting `CancellationToken`.
3. **Thread-safe `InMemoryBus`:** Replace `Dictionary` + `DelegateAdjuster` with `ConcurrentDictionary<Type, ImmutableArray<Func<IMessage, CancellationToken, Task>>>` and polymorphic dispatch by `command.GetType()`.
4. **Correct `AggregateRoot` & `Repository<T>` semantics:**
   - Initialize `AggregateRoot.Version = -1`; increment on `LoadsFromHistory` and advance by `_changes.Count` inside `MarkChangesAsCommitted()` (called by `Repository<T>.SaveAsync` after persistence).
   - Dispatch `Apply(TEvent)` via cached reflection (`ConcurrentDictionary<(Type, Type), MethodInfo?>`) supporting `private` handlers and preserving original exception stack traces via `ExceptionDispatchInfo`.
5. **Introduce `Documenta.Domain`:** Separate domain logic (`DocumentAggregate`, commands, events, `DocumentCommandHandlers`) and CQRS projections (`IDocumentReadStore`, `InMemoryDocumentReadStore`, `DocumentReadModelProjector`, `DocumentTimeTravelService`) from infrastructure plumbing.
6. **Startup projection catch-up:** Add `IEventStore.GetAllEventsAsync` so `DocumentProjectionInitializer` rebuilds in-memory read models from persisted events on application startup.

## Alternatives Considered

- **Adopt an external CQRS/ES framework (e.g., Marten, EventStoreDB, MediatR):** Adds operational or licensing complexity and obscures the lightweight custom CQRS/ES core that defines DocumentaWeb.
- **Keep `dynamic` dispatch in `AggregateRoot`:** Requires `public` `Apply` methods and incurs DLR binder overhead; cached reflection keeps encapsulation intact and eliminates `Microsoft.CSharp` runtime binding.

## Consequences

### Positive
- Optimistic concurrency (`expectedVersion`) works accurately across create, update, and rehydrate cycles.
- Clean separation between write model (`DocumentAggregate`), event store (`IEventStore`), and query projections (`IDocumentReadStore`), enabling version time-travel replay.

### Trade-offs & Follow-ups
- In-memory read projections scale well for small-to-medium streams via startup replay; very large event stores will eventually benefit from persistent MongoDB read projections and aggregate snapshots.
- `InMemoryBus` is single-process; multi-replica deployments would require an outbox/message broker (e.g., RabbitMQ, Kafka, or MongoDB Change Streams).
