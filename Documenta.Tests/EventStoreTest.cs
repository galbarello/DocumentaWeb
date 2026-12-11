using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Storage;
using Documenta.Tests.Storage;
using MongoDB.Bson;
using MongoDB.Driver;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class EventStoreTests
{
    private sealed class SampleEvent(string name) : Event
    {
        public string Name { get; } = name;
    }

    [Test]
    public void ShouldCreateMongoStoreWithDatabase()
    {
        var client = new MongoClient("mongodb://localhost:27017");
        var database = client.GetDatabase("documenta_test");

        IEventStore store = new MongoStore(database);

        Assert.That(store, Is.Not.Null);
    }

    [Test]
    [Explicit("Requires a running MongoDB instance at mongodb://localhost:27017")]
    [Category("Integration")]
    public async Task ShouldConnectToUnderlyingMongoPersistence()
    {
        var connectionString = Environment.GetEnvironmentVariable("DOCUMENTA_MONGODB_URI") ?? "mongodb://localhost:27017";
        var client = new MongoClient(connectionString);
        var store = new MongoStore(client.GetDatabase("documenta_integration_test"));

        var connected = await store.PingAsync();

        Assert.That(connected, Is.True);
    }

    [Test]
    public async Task InMemoryStore_SavesVersionsAndPublishesEvents()
    {
        var published = new List<SampleEvent>();
        var bus = new InMemoryBus();
        bus.RegisterHandler<SampleEvent>(e => published.Add(e));

        IEventStore store = new FakeEventStore(bus);
        var aggregateId = Guid.NewGuid();

        await store.SaveEventsAsync(
            aggregateId,
            [new SampleEvent("first"), new SampleEvent("second")],
            expectedVersion: -1);

        var loaded = await store.GetEventsForAggregateAsync(aggregateId);

        Assert.That(loaded, Has.Count.EqualTo(2));
        Assert.That(loaded[0].Version, Is.EqualTo(0));
        Assert.That(loaded[1].Version, Is.EqualTo(1));
        Assert.That(published, Has.Count.EqualTo(2));
        Assert.That(published.Select(e => e.Name), Is.EqualTo(new[] { "first", "second" }));
    }

    [Test]
    public void InMemoryStore_ThrowsAggregateNotFoundWhenUnknown()
    {
        IEventStore store = new FakeEventStore();

        Assert.ThrowsAsync<AggregateNotFoundException>(
            async () => await store.GetEventsForAggregateAsync(Guid.NewGuid()));
    }

    [Test]
    public async Task InMemoryStore_ThrowsConcurrencyExceptionOnVersionMismatch()
    {
        IEventStore store = new FakeEventStore();
        var aggregateId = Guid.NewGuid();

        await store.SaveEventsAsync(aggregateId, [new SampleEvent("v0")], expectedVersion: -1);

        Assert.ThrowsAsync<ConcurrencyException>(
            async () => await store.SaveEventsAsync(aggregateId, [new SampleEvent("stale")], expectedVersion: 5));
    }

    [Test]
    [Explicit("Requires a running MongoDB instance at mongodb://localhost:27017")]
    [Category("Integration")]
    public async Task MongoStore_VerifyIntegrityAsync_DetectsDirectMongoTampering()
    {
        var connectionString = Environment.GetEnvironmentVariable("DOCUMENTA_MONGODB_URI") ?? "mongodb://localhost:27017";
        var client = new MongoClient(connectionString);
        var database = client.GetDatabase("documenta_integration_test");
        var collectionName = $"events_tamper_test_{Guid.NewGuid():N}";
        var store = new MongoStore(database, collectionName: collectionName);

        try
        {
            await store.EnsureIndexesAsync();

            var aggregateId = Guid.NewGuid();
            var otherAggregateId = Guid.NewGuid();

            await store.SaveEventsAsync(
                aggregateId,
                [new SampleEvent("v0"), new SampleEvent("v1"), new SampleEvent("v2")],
                expectedVersion: -1);
            await store.SaveEventsAsync(
                otherAggregateId,
                [new SampleEvent("other-v0")],
                expectedVersion: -1);

            var initialResult = await store.VerifyIntegrityAsync();
            Assert.That(initialResult.IsValid, Is.True);
            Assert.That(initialResult.TotalEventsChecked, Is.EqualTo(4));
            Assert.That(initialResult.VerifiedEvents, Is.EqualTo(4));

            IMongoCollection<BsonDocument> rawCollection = database.GetCollection<BsonDocument>(collectionName);
            var filter = Builders<BsonDocument>.Filter.And(
                Builders<BsonDocument>.Filter.Eq("AggregateId", new BsonBinaryData(aggregateId, GuidRepresentation.Standard)),
                Builders<BsonDocument>.Filter.Eq("Version", 1));
            var update = Builders<BsonDocument>.Update.Set("Payload", "{\"name\":\"tampered-in-mongo\"}");

            var updateResult = await rawCollection.UpdateOneAsync(filter, update);
            Assert.That(updateResult.ModifiedCount, Is.EqualTo(1));

            var tamperedResult = await store.VerifyIntegrityAsync();
            Assert.That(tamperedResult.IsValid, Is.False);
            Assert.That(tamperedResult.CompromisedEvents, Has.Count.EqualTo(1));
            Assert.That(tamperedResult.CompromisedEvents[0].AggregateId, Is.EqualTo(aggregateId));
            Assert.That(tamperedResult.CompromisedEvents[0].Version, Is.EqualTo(1));
        }
        finally
        {
            await database.DropCollectionAsync(collectionName);
        }
    }
}
