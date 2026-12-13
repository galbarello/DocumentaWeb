namespace Documenta.Infrastructure.Storage;

public interface IEventStore
{
    Task SaveEventsAsync(
        Guid aggregateId,
        IEnumerable<Event> events,
        int expectedVersion,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Event>> GetEventsForAggregateAsync(
        Guid aggregateId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoredEventEnvelope>> GetAllEventsAsync(
        CancellationToken cancellationToken = default);

    Task<IntegrityVerificationResult> VerifyIntegrityAsync(
        CancellationToken cancellationToken = default);

    Task<IntegrityVerificationResult> VerifyIntegrityAsync(
        bool allowLegacyUnhashed,
        CancellationToken cancellationToken = default);

    async Task<IntegrityVerificationResult> VerifyAggregatesIntegrityAsync(
        IReadOnlyCollection<Guid> aggregateIds,
        bool allowLegacyUnhashed = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(aggregateIds);
        if (aggregateIds.Count == 0)
        {
            return new IntegrityVerificationResult(true, 0, 0, 0, 0, [], DateTimeOffset.UtcNow);
        }

        var idSet = aggregateIds as IReadOnlySet<Guid> ?? aggregateIds.ToHashSet();
        var full = await VerifyIntegrityAsync(allowLegacyUnhashed, cancellationToken).ConfigureAwait(false);
        var scoped = full.CompromisedEvents.Where(c => idSet.Contains(c.AggregateId)).ToList();
        return new IntegrityVerificationResult(
            scoped.Count == 0,
            full.TotalEventsChecked,
            full.VerifiedEvents,
            full.UnhashedEvents,
            idSet.Count,
            scoped,
            DateTimeOffset.UtcNow);
    }
}
