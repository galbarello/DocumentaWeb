using Documenta.Domain.Documents;
using Documenta.Infrastructure.Storage;

namespace Documenta.Domain.ReadModels;

public sealed record DocumentSnapshot(
    Guid Id,
    string Title,
    string Content,
    DocumentStatus Status,
    IReadOnlyList<string> Tags,
    int Version,
    DateTimeOffset UpdatedAtUtc);

public sealed class DocumentTimeTravelService(IEventStore eventStore)
{
    private readonly IEventStore _eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));

    public async Task<DocumentSnapshot> ReplayToVersionAsync(
        Guid documentId,
        int targetVersion,
        CancellationToken cancellationToken = default)
    {
        var events = await _eventStore.GetEventsForAggregateAsync(documentId, cancellationToken).ConfigureAwait(false);
        var slice = events.Where(e => e.Version <= targetVersion).OrderBy(e => e.Version).ToList();

        if (slice.Count == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetVersion), $"No events exist at or before version {targetVersion}.");
        }

        var aggregate = new DocumentAggregate();
        aggregate.LoadsFromHistory(slice);

        return new DocumentSnapshot(
            aggregate.Id,
            aggregate.Title,
            aggregate.Content,
            aggregate.Status,
            aggregate.Tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
            aggregate.Version,
            aggregate.UpdatedAtUtc);
    }
}
