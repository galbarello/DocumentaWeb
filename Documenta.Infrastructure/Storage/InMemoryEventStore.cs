using System.Text.Json;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Observability;

namespace Documenta.Infrastructure.Storage;

public class InMemoryEventStore(
    IPublisher? publisher = null,
    JsonSerializerOptions? serializerOptions = null) : IEventStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, List<StoredEventEnvelope>> _streams = [];
    private readonly List<StoredEventEnvelope> _timeline = [];
    private readonly Dictionary<Guid, List<StoredEventDocument>> _documentsByAggregate = [];
    private readonly List<StoredEventDocument> _documents = [];
    private readonly IPublisher? _publisher = publisher;
    private readonly JsonSerializerOptions _serializerOptions =
        serializerOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);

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

        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("eventstore.save");
        activity?.SetTag("storage.mode", "inmemory");
        activity?.SetTag("aggregate.id", aggregateId.ToString());
        activity?.SetTag("event.count", eventList.Count);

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

            if (!_documentsByAggregate.TryGetValue(aggregateId, out var aggregateDocs))
            {
                aggregateDocs = [];
                _documentsByAggregate.Add(aggregateId, aggregateDocs);
            }

            var latestDoc = aggregateDocs.Count > 0 ? aggregateDocs[^1] : null;
            var previousHash = string.IsNullOrEmpty(latestDoc?.EventHash)
                ? EventHashCalculator.GenesisHash
                : latestDoc.EventHash;

            var version = descriptors.Count == 0 ? -1 : descriptors[^1].Version;
            var now = EventHashCalculator.NormalizeTimestampUtc(DateTimeOffset.UtcNow);

            foreach (var @event in eventList)
            {
                version++;
                @event.Version = version;

                var eventType = @event.GetType();
                var typeName = eventType.AssemblyQualifiedName
                    ?? throw new InvalidOperationException($"Cannot resolve assembly-qualified name for event type '{eventType}'.");
                var payload = JsonSerializer.Serialize(@event, eventType, _serializerOptions);
                var eventHash = EventHashCalculator.ComputeHash(previousHash, aggregateId, version, typeName, payload, now);

                var doc = new StoredEventDocument
                {
                    AggregateId = aggregateId,
                    Version = version,
                    EventType = typeName,
                    Payload = payload,
                    TimestampUtc = now,
                    PreviousHash = previousHash,
                    EventHash = eventHash
                };

                aggregateDocs.Add(doc);
                _documents.Add(doc);
                previousHash = eventHash;

                var envelope = new StoredEventEnvelope(aggregateId, version, @event, now);
                descriptors.Add(envelope);
                _timeline.Add(envelope);
            }
        }

        foreach (var @event in eventList)
        {
            DocumentaTelemetry.EventsAppended.Add(
                1,
                new KeyValuePair<string, object?>("storage", "inmemory"),
                new KeyValuePair<string, object?>("event_type", @event.GetType().Name));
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

    public Task<IntegrityVerificationResult> VerifyIntegrityAsync(
        CancellationToken cancellationToken = default) =>
        VerifyIntegrityAsync(allowLegacyUnhashed: false, cancellationToken);

    public Task<IntegrityVerificationResult> VerifyIntegrityAsync(
        bool allowLegacyUnhashed,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("eventstore.verify_chain");
        activity?.SetTag("storage.mode", "inmemory");

        List<StoredEventDocument> snapshot;
        lock (_lock)
        {
            snapshot = [.. _documents];
        }

        var result = EventChainVerifier.Verify(snapshot, allowLegacyUnhashed);
        activity?.SetTag("integrity.valid", result.IsValid);
        activity?.SetTag("integrity.verified_events", result.VerifiedEvents);
        return Task.FromResult(result);
    }

    public Task<IntegrityVerificationResult> VerifyAggregatesIntegrityAsync(
        IReadOnlyCollection<Guid> aggregateIds,
        bool allowLegacyUnhashed = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(aggregateIds);
        cancellationToken.ThrowIfCancellationRequested();
        if (aggregateIds.Count == 0)
        {
            return Task.FromResult(new IntegrityVerificationResult(true, 0, 0, 0, 0, [], DateTimeOffset.UtcNow));
        }

        List<StoredEventDocument> snapshot = [];
        lock (_lock)
        {
            foreach (var id in aggregateIds.Distinct())
            {
                if (_documentsByAggregate.TryGetValue(id, out var aggDocs))
                {
                    snapshot.AddRange(aggDocs);
                }
            }
        }

        return Task.FromResult(EventChainVerifier.Verify(snapshot, allowLegacyUnhashed));
    }

    internal IReadOnlyList<StoredEventDocument> GetStoredDocumentsSnapshot()
    {
        lock (_lock)
        {
            return [.. _documents];
        }
    }
}
