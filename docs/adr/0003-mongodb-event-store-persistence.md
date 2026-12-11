# ADR-0003: MongoDB 8.0 Event Store Persistence & Serialization

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

The legacy `MongoStore` class was an unimplemented stub (`NotImplementedException`) with no MongoDB driver referenced, and `EventStoreTest` had a placeholder failing connectivity test. Modern `MongoDB.Driver` 3.x enforces stricter BSON polymorphic deserialization security and explicit `GuidRepresentation` rules compared to 2013-era drivers.

## Decision

1. **Use `MongoDB.Driver` `3.14.1` targeting MongoDB `8.0`:** Inject `IMongoDatabase` and optional `IPublisher` into `MongoStore`.
2. **Envelope document + `System.Text.Json` payload:** Persist `StoredEventDocument` containing:
   - `[BsonId] ObjectId Id` (monotonic ordering for global `GetAllEventsAsync` replay)
   - `[BsonGuidRepresentation(GuidRepresentation.Standard)] Guid AggregateId`
   - `int Version`
   - `string EventType` (assembly-qualified type name)
   - `string Payload` (`System.Text.Json` serialized event body)
   - `DateTimeOffset TimestampUtc`
3. **Optimistic concurrency enforcement:**
   - Pre-check the latest stored version against `expectedVersion` before inserting.
   - Enforce atomicity at the database layer via a unique compound index `ux_aggregate_version` on `(AggregateId, Version)`, created automatically on startup by `MongoIndexInitializer`, translating `DuplicateKey` write errors into `ConcurrencyException`.
4. **Dual storage mode in `Documenta.Web`:** Automatically use `MongoStore` when `ConnectionStrings:MongoDb` is configured and fall back to `InMemoryEventStore` when unconfigured (enabling frictionless local runs and unit tests).
5. **Health & integration verification:** Expose `MongoStore.PingAsync()` for `/health/ready` and mark live MongoDB tests with `[Explicit]` + `[Category("Integration")]`.

## Alternatives Considered

- **Native BSON polymorphic serialization (`BsonClassMap` / `BsonKnownTypes`):** Requires global static registration of every event subclass and custom `ObjectSerializer` allowlists in `MongoDB.Driver` 3.x, making schema evolution and testing more brittle.
- **EventStoreDB / PostgreSQL (Marten):** Moves away from the repository's explicit MongoDB event store direction established in commit `b0c5730`.

## Consequences

### Positive
- Zero global BSON class-map state, consistent UUID standard representation, and human-readable JSON payloads that directly power the UI Event Audit Inspector.
- Database-enforced optimistic concurrency prevents race conditions even under concurrent writers.

### Trade-offs & Follow-ups
- Storing `AssemblyQualifiedName` couples stored events to CLR type names; future event schema evolution or class renames should introduce an explicit event-type registry/upcaster mapping stable string names (e.g., `"document.created.v1"`) to CLR types.
