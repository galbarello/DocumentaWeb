namespace Documenta.Infrastructure.Storage;

public sealed record StoredEventEnvelope(
    Guid AggregateId,
    int Version,
    Event Event,
    DateTimeOffset TimestampUtc);
