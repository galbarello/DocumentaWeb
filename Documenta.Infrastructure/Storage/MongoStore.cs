using System.Collections.Concurrent;
using System.Text.Json;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Observability;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Documenta.Infrastructure.Storage;

public partial class MongoStore : IEventStore
{
    private sealed record VerifiedStreamWatermark(int Version, string EventHash, DateTimeOffset FullVerifiedAtUtc);
    private sealed record StreamHeadProjection(int Version, string? EventHash);

    private static readonly ConcurrentDictionary<string, Type> EventTypeCache = new(StringComparer.Ordinal);
    private static readonly TimeSpan IntegrityWatermarkTtl = TimeSpan.FromSeconds(60);
    private const int VerifyCursorBatchSize = 500;

    private readonly IMongoDatabase _database;
    private readonly IMongoCollection<StoredEventDocument> _collection;
    private readonly IPublisher? _publisher;
    private readonly JsonSerializerOptions _serializerOptions;
    private readonly ConcurrentDictionary<Guid, VerifiedStreamWatermark> _verifiedWatermarks = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _verifyLocks = new();

    public MongoStore(
        IMongoDatabase database,
        IPublisher? publisher = null,
        string collectionName = "events",
        JsonSerializerOptions? serializerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionName);

        _database = database;
        _collection = database.GetCollection<StoredEventDocument>(collectionName);
        _publisher = publisher;
        _serializerOptions = serializerOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);
    }

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        var indexKeys = Builders<StoredEventDocument>.IndexKeys
            .Ascending(d => d.AggregateId)
            .Ascending(d => d.Version);

        var indexModel = new CreateIndexModel<StoredEventDocument>(
            indexKeys,
            new CreateIndexOptions
            {
                Name = "ux_aggregate_version",
                Unique = true
            });

        await _collection.Indexes.CreateOneAsync(indexModel, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        var command = new BsonDocument("ping", 1);
        await _database.RunCommandAsync<BsonDocument>(command, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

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
        activity?.SetTag("storage.mode", "mongodb");
        activity?.SetTag("aggregate.id", aggregateId.ToString());
        activity?.SetTag("event.count", eventList.Count);

        var latest = await _collection
            .Find(d => d.AggregateId == aggregateId)
            .SortByDescending(d => d.Version)
            .Limit(1)
            .Project(d => new StreamHeadProjection(d.Version, d.EventHash))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var currentVersion = latest?.Version ?? -1;
        if (expectedVersion != -1 && currentVersion != expectedVersion)
        {
            throw new ConcurrencyException(aggregateId, expectedVersion, currentVersion);
        }

        var version = expectedVersion == -1 ? currentVersion : expectedVersion;
        var initialPreviousHash = string.IsNullOrEmpty(latest?.EventHash)
            ? EventHashCalculator.GenesisHash
            : latest.EventHash;
        var previousHash = initialPreviousHash;
        var documents = new List<StoredEventDocument>(eventList.Count);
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

            documents.Add(new StoredEventDocument
            {
                AggregateId = aggregateId,
                Version = version,
                EventType = typeName,
                Payload = payload,
                TimestampUtc = now,
                PreviousHash = previousHash,
                EventHash = eventHash
            });

            previousHash = eventHash;
        }

        try
        {
            if (documents.Count == 1)
            {
                await _collection.InsertOneAsync(documents[0], cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await _collection.InsertManyAsync(documents, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (MongoBulkWriteException<StoredEventDocument> ex) when (ex.WriteErrors.Any(e => e.Category == ServerErrorCategory.DuplicateKey))
        {
            throw new ConcurrencyException(
                $"Concurrency conflict while saving events for aggregate '{aggregateId}'.",
                ex);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            throw new ConcurrencyException(
                $"Concurrency conflict while saving events for aggregate '{aggregateId}'.",
                ex);
        }

        // Advance existing verified watermark in O(1) for the newly appended valid hash chain tip.
        var lastInserted = documents[^1];
        if (_verifiedWatermarks.TryGetValue(aggregateId, out var existingWm)
            && existingWm.Version == currentVersion
            && string.Equals(existingWm.EventHash, initialPreviousHash, StringComparison.Ordinal))
        {
            _verifiedWatermarks[aggregateId] = existingWm with
            {
                Version = lastInserted.Version,
                EventHash = lastInserted.EventHash
            };
        }

        foreach (var @event in eventList)
        {
            DocumentaTelemetry.EventsAppended.Add(
                1,
                new KeyValuePair<string, object?>("storage", "mongodb"),
                new KeyValuePair<string, object?>("event_type", @event.GetType().Name));
        }

        if (_publisher is not null)
        {
            foreach (var @event in eventList)
            {
                await _publisher.PublishAsync(@event, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<IReadOnlyList<Event>> GetEventsForAggregateAsync(
        Guid aggregateId,
        CancellationToken cancellationToken = default)
    {
        var documents = await _collection
            .Find(d => d.AggregateId == aggregateId)
            .SortBy(d => d.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (documents.Count == 0)
        {
            throw new AggregateNotFoundException(aggregateId);
        }

        return documents.Select(DeserializeEvent).ToList();
    }

    public async Task<IReadOnlyList<StoredEventEnvelope>> GetAllEventsAsync(
        CancellationToken cancellationToken = default)
    {
        var documents = await _collection
            .Find(FilterDefinition<StoredEventDocument>.Empty)
            .SortBy(d => d.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return documents
            .Select(doc => new StoredEventEnvelope(doc.AggregateId, doc.Version, DeserializeEvent(doc), doc.TimestampUtc))
            .ToList();
    }

    private Event DeserializeEvent(StoredEventDocument doc)
    {
        var eventType = EventTypeCache.GetOrAdd(
            doc.EventType,
            static name => Type.GetType(name)
                ?? throw new InvalidOperationException($"Unable to resolve event type '{name}'."));

        var deserialized = JsonSerializer.Deserialize(doc.Payload, eventType, _serializerOptions) as Event
            ?? throw new InvalidOperationException($"Failed to deserialize payload for event type '{doc.EventType}'.");

        deserialized.Version = doc.Version;
        return deserialized;
    }
}
