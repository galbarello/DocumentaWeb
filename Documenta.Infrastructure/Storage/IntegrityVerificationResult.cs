namespace Documenta.Infrastructure.Storage;

public sealed record CompromisedEventRecord(
    Guid AggregateId,
    int Version,
    string EventType,
    string Reason,
    string? ExpectedHash,
    string? ActualHash);

public sealed record IntegrityVerificationResult(
    bool IsValid,
    int TotalEventsChecked,
    int VerifiedEvents,
    int UnhashedEvents,
    int AggregatesChecked,
    IReadOnlyList<CompromisedEventRecord> CompromisedEvents,
    DateTimeOffset VerifiedAtUtc);
