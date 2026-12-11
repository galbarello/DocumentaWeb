using Documenta.Infrastructure.Bus;

namespace Documenta.Infrastructure.Storage;

public class InMemoryEventStore(IPublisher? publisher = null) : IEventStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, List<StoredEventEnvelope>> _streams = [];
    private readonly List<StoredEventEnvelope> _timeline = [];
    private readonly IPublisher? _publisher = publisher;

    public async Task SaveEventsAsync(
        Guid aggregateId,
        IEnumerable<Event> events,
        int expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);

        var eventList = events as IList<Event> ?? events.ToList();
        if (eventList.Count == 0)
        {
            return;
        }

        lock (_lock)
        {
            if (!_streams.TryGetValue(aggregateId, out var descriptors))
            {
                if (expectedVersion != -1)
                {
                    throw new ConcurrencyException(aggregateId, expectedVersion, -1);
                }

                descriptors = [];
                _streams.Add(aggregateId, descriptors);
            }
            else if (expectedVersion != -1 && descriptors[^1].Version != expectedVersion)
            {
                throw new ConcurrencyException(aggregateId, expectedVersion, descriptors[^1].Version);
            }

            var version = descriptors.Count == 0 ? -1 : descriptors[^1].Version;
            var now = DateTimeOffset.UtcNow;
            foreach (var @event in eventList)
            {
                version++;
                @event.Version = version;
                var envelope = new StoredEventEnvelope(aggregateId, version, @event, now);
                descriptors.Add(envelope);
                _timeline.Add(envelope);
            }
        }

        if (_publisher is not null)
        {
            foreach (var @event in eventList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _publisher.PublishAsync(@event, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public Task<IReadOnlyList<Event>> GetEventsForAggregateAsync(
        Guid aggregateId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (!_streams.TryGetValue(aggregateId, out var descriptors) || descriptors.Count == 0)
            {
                throw new AggregateNotFoundException(aggregateId);
            }

            IReadOnlyList<Event> result = descriptors.Select(d => d.Event).ToList();
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<StoredEventEnvelope>> GetAllEventsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            IReadOnlyList<StoredEventEnvelope> result = [.. _timeline];
            return Task.FromResult(result);
        }
    }
}
