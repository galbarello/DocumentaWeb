using Documenta.Infrastructure.Storage;

namespace Documenta.Infrastructure.Domain;

public class Repository<T>(IEventStore storage) : IRepository<T> where T : AggregateRoot, new()
{
    private readonly IEventStore _storage = storage ?? throw new ArgumentNullException(nameof(storage));

    public async Task SaveAsync(T aggregate, int expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(aggregate);

        var uncommitted = aggregate.GetUncommittedChanges();
        if (uncommitted.Count == 0)
        {
            return;
        }

        await _storage.SaveEventsAsync(aggregate.Id, uncommitted, expectedVersion, cancellationToken)
            .ConfigureAwait(false);

        aggregate.MarkChangesAsCommitted();
    }

    public async Task<T> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var aggregate = new T();
        var events = await _storage.GetEventsForAggregateAsync(id, cancellationToken).ConfigureAwait(false);
        aggregate.LoadsFromHistory(events);
        return aggregate;
    }
}
