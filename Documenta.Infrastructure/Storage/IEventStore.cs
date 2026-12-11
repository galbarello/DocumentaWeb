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
}
