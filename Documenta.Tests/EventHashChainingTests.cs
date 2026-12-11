using Documenta.Infrastructure;
using Documenta.Infrastructure.Storage;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class EventHashChainingTests
{
    private sealed class TestDomainEvent(string title) : Event
    {
        public string Title { get; } = title;
    }

    private static List<StoredEventDocument> BuildValidChain(Guid aggregateId, int count, DateTimeOffset? baseTime = null)
    {
        var docs = new List<StoredEventDocument>(count);
        var timestamp = EventHashCalculator.NormalizeTimestampUtc(
            baseTime ?? new DateTimeOffset(2026, 12, 11, 12, 0, 0, 123, TimeSpan.Zero));
        var previousHash = EventHashCalculator.GenesisHash;

        for (var version = 0; version < count; version++)
        {
            var eventType = typeof(TestDomainEvent).AssemblyQualifiedName!;
            var payload = $"{{\"title\":\"event-{version}\"}}";
            var ts = timestamp.AddSeconds(version);
            var eventHash = EventHashCalculator.ComputeHash(
                previousHash,
                aggregateId,
                version,
                eventType,
                payload,
                ts);

            docs.Add(new StoredEventDocument
            {
                Id = ObjectId.GenerateNewId(),
                AggregateId = aggregateId,
                Version = version,
                EventType = eventType,
                Payload = payload,
                TimestampUtc = ts,
                PreviousHash = previousHash,
                EventHash = eventHash
            });

            previousHash = eventHash;
        }

        return docs;
    }

    [Test]
    public void GenesisHash_IsSixtyFourZeroHexCharacters()
    {
        var genesisHash = EventHashCalculator.GenesisHash;
        Assert.That(genesisHash, Is.EqualTo(new string('0', 64)));
        Assert.That(genesisHash, Has.Length.EqualTo(64));
    }

    [Test]
    public void ComputeHash_IsDeterministicAndLowercaseSha256Hex()
    {
        var aggregateId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var timestamp = new DateTimeOffset(2026, 12, 11, 21, 30, 45, 789, TimeSpan.Zero);

        var hash1 = EventHashCalculator.ComputeHash(
            EventHashCalculator.GenesisHash,
            aggregateId,
            0,
            "SampleEvent",
            "{\"name\":\"alpha\"}",
            timestamp);

        var hash2 = EventHashCalculator.ComputeHash(
            EventHashCalculator.GenesisHash,
            aggregateId,
            0,
            "SampleEvent",
            "{\"name\":\"alpha\"}",
            timestamp);

        Assert.That(hash1, Is.EqualTo(hash2));
        Assert.That(hash1, Has.Length.EqualTo(64));
        Assert.That(hash1, Is.EqualTo(hash1.ToLowerInvariant()));
        Assert.That(hash1, Does.Match("^[0-9a-f]{64}$"));
    }

    [Test]
    public void NormalizeTimestampUtc_MatchesBsonMillisecondRoundTripParity()
    {
        // Include sub-millisecond ticks (4567 extra ticks = 0.4567 ms) and non-UTC offset.
        var originalWithSubMs = new DateTimeOffset(2026, 12, 11, 15, 45, 12, 345, TimeSpan.FromHours(-3))
            .AddTicks(4567);

        var normalized = EventHashCalculator.NormalizeTimestampUtc(originalWithSubMs);
        var bsonMilliseconds = normalized.ToUnixTimeMilliseconds();
        var bsonRoundTripped = DateTimeOffset.FromUnixTimeMilliseconds(bsonMilliseconds);

        Assert.That(normalized.Offset, Is.EqualTo(TimeSpan.Zero));
        Assert.That(normalized, Is.EqualTo(bsonRoundTripped));
        Assert.That(
            EventHashCalculator.FormatTimestampUtc(originalWithSubMs),
            Is.EqualTo(EventHashCalculator.FormatTimestampUtc(bsonRoundTripped)));

        var aggregateId = Guid.NewGuid();
        var hashFromSubMs = EventHashCalculator.ComputeHash(
            EventHashCalculator.GenesisHash,
            aggregateId,
            0,
            "SampleEvent",
            "{}",
            originalWithSubMs);

        var hashFromBsonRoundTrip = EventHashCalculator.ComputeHash(
            EventHashCalculator.GenesisHash,
            aggregateId,
            0,
            "SampleEvent",
            "{}",
            bsonRoundTripped);

        Assert.That(hashFromSubMs, Is.EqualTo(hashFromBsonRoundTrip));
    }

    [Test]
    public async Task InMemoryEventStore_EmptyStore_VerifiesValidWithZeroCounts()
    {
        IEventStore store = new InMemoryEventStore();

        var result = await store.VerifyIntegrityAsync();

        Assert.That(result.IsValid, Is.True);
        Assert.That(result.TotalEventsChecked, Is.Zero);
        Assert.That(result.VerifiedEvents, Is.Zero);
        Assert.That(result.UnhashedEvents, Is.Zero);
        Assert.That(result.AggregatesChecked, Is.Zero);
        Assert.That(result.CompromisedEvents, Is.Empty);
    }

    [Test]
    public void EventChainVerifier_EmptyDocuments_VerifiesValidWithZeroCounts()
    {
        var result = EventChainVerifier.Verify([]);

        Assert.That(result.IsValid, Is.True);
        Assert.That(result.TotalEventsChecked, Is.Zero);
        Assert.That(result.VerifiedEvents, Is.Zero);
        Assert.That(result.UnhashedEvents, Is.Zero);
        Assert.That(result.AggregatesChecked, Is.Zero);
        Assert.That(result.CompromisedEvents, Is.Empty);
    }

    [Test]
    public async Task InMemoryEventStore_ChainsPerAggregateAcrossBatchAndSubsequentSaves()
    {
        var store = new InMemoryEventStore();
        var aggA = Guid.NewGuid();
        var aggB = Guid.NewGuid();

        // Batch multi-event save for aggA (v0, v1)
        await store.SaveEventsAsync(
            aggA,
            [new TestDomainEvent("A-0"), new TestDomainEvent("A-1")],
            expectedVersion: -1);

        // Independent stream aggB (v0)
        await store.SaveEventsAsync(
            aggB,
            [new TestDomainEvent("B-0")],
            expectedVersion: -1);

        // Subsequent save on aggA (v2)
        await store.SaveEventsAsync(
            aggA,
            [new TestDomainEvent("A-2")],
            expectedVersion: 1);

        var docs = store.GetStoredDocumentsSnapshot();
        var docsA = docs.Where(d => d.AggregateId == aggA).OrderBy(d => d.Version).ToList();
        var docsB = docs.Where(d => d.AggregateId == aggB).OrderBy(d => d.Version).ToList();

        Assert.That(docsA, Has.Count.EqualTo(3));
        Assert.That(docsB, Has.Count.EqualTo(1));

        // Aggregate A chain linkage
        Assert.That(docsA[0].Version, Is.EqualTo(0));
        Assert.That(docsA[0].PreviousHash, Is.EqualTo(EventHashCalculator.GenesisHash));
        Assert.That(docsA[0].EventHash, Is.EqualTo(EventHashCalculator.ComputeHash(docsA[0])));

        Assert.That(docsA[1].Version, Is.EqualTo(1));
        Assert.That(docsA[1].PreviousHash, Is.EqualTo(docsA[0].EventHash));
        Assert.That(docsA[1].EventHash, Is.EqualTo(EventHashCalculator.ComputeHash(docsA[1])));

        Assert.That(docsA[2].Version, Is.EqualTo(2));
        Assert.That(docsA[2].PreviousHash, Is.EqualTo(docsA[1].EventHash));
        Assert.That(docsA[2].EventHash, Is.EqualTo(EventHashCalculator.ComputeHash(docsA[2])));

        // Aggregate B is isolated and starts its own chain at GenesisHash
        Assert.That(docsB[0].Version, Is.EqualTo(0));
        Assert.That(docsB[0].PreviousHash, Is.EqualTo(EventHashCalculator.GenesisHash));
        Assert.That(docsB[0].EventHash, Is.EqualTo(EventHashCalculator.ComputeHash(docsB[0])));

        var verification = await store.VerifyIntegrityAsync();
        Assert.That(verification.IsValid, Is.True);
        Assert.That(verification.TotalEventsChecked, Is.EqualTo(4));
        Assert.That(verification.VerifiedEvents, Is.EqualTo(4));
        Assert.That(verification.UnhashedEvents, Is.Zero);
        Assert.That(verification.AggregatesChecked, Is.EqualTo(2));
        Assert.That(verification.CompromisedEvents, Is.Empty);
    }

    [Test]
    public async Task InMemoryEventStore_DetectsDirectDocumentTampering()
    {
        var store = new InMemoryEventStore();
        var aggId = Guid.NewGuid();
        var otherAggId = Guid.NewGuid();

        await store.SaveEventsAsync(
            aggId,
            [new TestDomainEvent("v0"), new TestDomainEvent("v1"), new TestDomainEvent("v2")],
            expectedVersion: -1);
        await store.SaveEventsAsync(otherAggId, [new TestDomainEvent("other-v0")], expectedVersion: -1);

        var snapshot = store.GetStoredDocumentsSnapshot();
        var target = snapshot.Single(d => d.AggregateId == aggId && d.Version == 1);
        target.Payload = "{\"title\":\"tampered\"}";

        var result = await store.VerifyIntegrityAsync();

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.AggregatesChecked, Is.EqualTo(2));
        Assert.That(result.TotalEventsChecked, Is.EqualTo(4));
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(1));
    }

    [Test]
    public void Verify_DetectsTamperedPayload_FlagsExactAggregateAndVersion()
    {
        var aggId = Guid.NewGuid();
        var intactAgg = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 3);
        docs.AddRange(BuildValidChain(intactAgg, 2));

        docs[1].Payload = "{\"title\":\"hacked\"}";

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].ExpectedHash, Is.EqualTo(EventHashCalculator.ComputeHash(docs[1])));
        Assert.That(result.CompromisedEvents[0].ActualHash, Is.EqualTo(docs[1].EventHash));
    }

    [Test]
    public void Verify_DetectsTamperedEventType_FlagsExactAggregateAndVersion()
    {
        var aggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 3);

        docs[0].EventType = "Tampered.Event.Type, Assembly";

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(0));
    }

    [Test]
    public void Verify_DetectsTamperedTimestampUtc_FlagsExactAggregateAndVersion()
    {
        var aggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 3);

        docs[2].TimestampUtc = docs[2].TimestampUtc.AddMilliseconds(1);

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(2));
    }

    [Test]
    public void Verify_DetectsTamperedAggregateId_FlagsMovedAndBrokenStreams()
    {
        var aggId = Guid.NewGuid();
        var rogueAggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 3);

        // Moving v1 to another AggregateId breaks both the moved doc's hash/version and leaves a gap at v2 of aggId.
        docs[1].AggregateId = rogueAggId;

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents.Any(c => c.AggregateId == rogueAggId && c.Version == 1), Is.True);
        Assert.That(result.CompromisedEvents.Any(c => c.AggregateId == aggId && c.Version == 2), Is.True);
    }

    [Test]
    public void Verify_DetectsTamperedVersion_FlagsExactCompromisedVersion()
    {
        var aggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 3);

        docs[1].Version = 9;

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents.Any(c => c.AggregateId == aggId && c.Version == 9), Is.True);
    }

    [Test]
    public void Verify_DetectsTamperedPreviousHash_FlagsExactAndSubsequentIfBroken()
    {
        var aggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 3);

        docs[1].PreviousHash = new string('a', 64);

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(1));
    }

    [Test]
    public void Verify_DetectsTamperedEventHash_FlagsModifiedAndNextLink()
    {
        var aggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 3);

        docs[0].EventHash = new string('f', 64);

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(2));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(0));
        Assert.That(result.CompromisedEvents[1].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[1].Version, Is.EqualTo(1));
    }

    [Test]
    public void Verify_DeletingIntermediateEvent_FlagsBrokenLinkageOnFollowingEvent()
    {
        var aggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 3);

        // Delete version 1 from stream.
        docs.RemoveAt(1);

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(2));
        Assert.That(result.CompromisedEvents[0].ExpectedHash, Is.EqualTo(docs[0].EventHash));
        Assert.That(result.CompromisedEvents[0].ActualHash, Is.EqualTo(docs[1].PreviousHash));
    }

    [Test]
    public void Verify_PureVersionGapWithMatchingHashes_FlagsGapWithNullExpectedAndActualHash()
    {
        var aggId = Guid.NewGuid();
        var ts = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
        var eventType = typeof(TestDomainEvent).AssemblyQualifiedName!;

        var doc0Hash = EventHashCalculator.ComputeHash(
            EventHashCalculator.GenesisHash, aggId, 0, eventType, "{\"title\":\"v0\"}", ts);
        var doc2Hash = EventHashCalculator.ComputeHash(
            doc0Hash, aggId, 2, eventType, "{\"title\":\"v2\"}", ts.AddSeconds(1));

        var docs = new List<StoredEventDocument>
        {
            new()
            {
                Id = ObjectId.GenerateNewId(),
                AggregateId = aggId,
                Version = 0,
                EventType = eventType,
                Payload = "{\"title\":\"v0\"}",
                TimestampUtc = ts,
                PreviousHash = EventHashCalculator.GenesisHash,
                EventHash = doc0Hash
            },
            new()
            {
                Id = ObjectId.GenerateNewId(),
                AggregateId = aggId,
                Version = 2,
                EventType = eventType,
                Payload = "{\"title\":\"v2\"}",
                TimestampUtc = ts.AddSeconds(1),
                PreviousHash = doc0Hash,
                EventHash = doc2Hash
            }
        };

        var result = EventChainVerifier.Verify(docs);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(2));
        Assert.That(result.CompromisedEvents[0].ExpectedHash, Is.Null);
        Assert.That(result.CompromisedEvents[0].ActualHash, Is.Null);
        Assert.That(result.CompromisedEvents[0].Reason, Does.Contain("gap"));
    }

    [Test]
    public void Verify_UnhashedEvents_RejectedByDefault_ToleratedOnlyAsLegacyPrefix()
    {
        var aggId = Guid.NewGuid();
        var ts = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
        var eventType = typeof(TestDomainEvent).AssemblyQualifiedName!;

        var legacyDoc = new StoredEventDocument
        {
            Id = ObjectId.GenerateNewId(),
            AggregateId = aggId,
            Version = 0,
            EventType = eventType,
            Payload = "{\"title\":\"legacy-v0\"}",
            TimestampUtc = ts,
            PreviousHash = string.Empty,
            EventHash = string.Empty
        };

        var hashedV1Hash = EventHashCalculator.ComputeHash(
            EventHashCalculator.GenesisHash, aggId, 1, eventType, "{\"title\":\"hashed-v1\"}", ts.AddSeconds(1));

        var hashedDoc = new StoredEventDocument
        {
            Id = ObjectId.GenerateNewId(),
            AggregateId = aggId,
            Version = 1,
            EventType = eventType,
            Payload = "{\"title\":\"hashed-v1\"}",
            TimestampUtc = ts.AddSeconds(1),
            PreviousHash = EventHashCalculator.GenesisHash,
            EventHash = hashedV1Hash
        };

        // Default policy rejects unhashed events
        var strictResult = EventChainVerifier.Verify([legacyDoc, hashedDoc], allowLegacyUnhashed: false);
        Assert.That(strictResult.IsValid, Is.False);
        Assert.That(strictResult.UnhashedEvents, Is.EqualTo(1));
        Assert.That(strictResult.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(strictResult.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(strictResult.CompromisedEvents[0].Version, Is.EqualTo(0));

        // Explicit legacy opt-in accepts unhashed prefix followed by GenesisHash-linked hashed event
        var legacyAllowedResult = EventChainVerifier.Verify([legacyDoc, hashedDoc], allowLegacyUnhashed: true);
        Assert.That(legacyAllowedResult.IsValid, Is.True);
        Assert.That(legacyAllowedResult.UnhashedEvents, Is.EqualTo(1));
        Assert.That(legacyAllowedResult.VerifiedEvents, Is.EqualTo(1));
        Assert.That(legacyAllowedResult.CompromisedEvents, Is.Empty);
    }

    [Test]
    public void Verify_UnhashedEventAfterHashedEvent_IsAlwaysRejectedEvenWithLegacyOptIn()
    {
        var aggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 2);

        docs.Add(new StoredEventDocument
        {
            Id = ObjectId.GenerateNewId(),
            AggregateId = aggId,
            Version = 2,
            EventType = typeof(TestDomainEvent).AssemblyQualifiedName!,
            Payload = "{\"title\":\"stripped-v2\"}",
            TimestampUtc = docs[1].TimestampUtc.AddSeconds(1),
            PreviousHash = string.Empty,
            EventHash = string.Empty
        });

        var result = EventChainVerifier.Verify(docs, allowLegacyUnhashed: true);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.UnhashedEvents, Is.EqualTo(1));
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(2));
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public void Verify_PartialHashFields_AlwaysRejectedEvenWithLegacyOptIn(
        bool keepPreviousHash,
        bool keepEventHash)
    {
        var aggId = Guid.NewGuid();
        var docs = BuildValidChain(aggId, 1);

        if (!keepPreviousHash)
        {
            docs[0].PreviousHash = string.Empty;
        }

        if (!keepEventHash)
        {
            docs[0].EventHash = string.Empty;
        }

        var result = EventChainVerifier.Verify(docs, allowLegacyUnhashed: true);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(result.CompromisedEvents[0].AggregateId, Is.EqualTo(aggId));
        Assert.That(result.CompromisedEvents[0].Version, Is.EqualTo(0));
    }

    [Test]
    public void Verify_NullPayloadOrEventTypeOnHashedDocument_FlagsCompromisedWithoutThrowing()
    {
        var aggPayloadNull = Guid.NewGuid();
        var docsPayloadNull = BuildValidChain(aggPayloadNull, 2);
        var originalPayloadDocHash = docsPayloadNull[1].EventHash;
        docsPayloadNull[1].Payload = null!;

        var payloadResult = EventChainVerifier.Verify(docsPayloadNull);
        Assert.That(payloadResult.IsValid, Is.False);
        Assert.That(payloadResult.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(payloadResult.CompromisedEvents[0].AggregateId, Is.EqualTo(aggPayloadNull));
        Assert.That(payloadResult.CompromisedEvents[0].Version, Is.EqualTo(1));
        Assert.That(payloadResult.CompromisedEvents[0].ExpectedHash, Is.Null);
        Assert.That(payloadResult.CompromisedEvents[0].ActualHash, Is.EqualTo(originalPayloadDocHash));

        // Real BSON deserialization round-trip with BsonNull.Value on Payload and EventType
        var aggBson = Guid.NewGuid();
        var bsonDocs = BuildValidChain(aggBson, 2);

        var rawDoc0 = bsonDocs[0].ToBsonDocument();
        rawDoc0["Payload"] = BsonNull.Value;
        var deserializedNullPayload = BsonSerializer.Deserialize<StoredEventDocument>(rawDoc0);

        var rawDoc1 = bsonDocs[1].ToBsonDocument();
        rawDoc1["EventType"] = BsonNull.Value;
        var deserializedNullEventType = BsonSerializer.Deserialize<StoredEventDocument>(rawDoc1);

        var bsonResult = EventChainVerifier.Verify([deserializedNullPayload, deserializedNullEventType]);
        Assert.That(bsonResult.IsValid, Is.False);
        Assert.That(bsonResult.CompromisedEvents, Has.Count.EqualTo(2));
        Assert.That(bsonResult.CompromisedEvents[0].AggregateId, Is.EqualTo(aggBson));
        Assert.That(bsonResult.CompromisedEvents[0].Version, Is.EqualTo(0));
        Assert.That(bsonResult.CompromisedEvents[0].ActualHash, Is.EqualTo(bsonDocs[0].EventHash));
        Assert.That(bsonResult.CompromisedEvents[1].AggregateId, Is.EqualTo(aggBson));
        Assert.That(bsonResult.CompromisedEvents[1].Version, Is.EqualTo(1));
        Assert.That(bsonResult.CompromisedEvents[1].ActualHash, Is.EqualTo(bsonDocs[1].EventHash));
    }

    [Test]
    public void Verify_DuplicateNegativeOrNonZeroInitialVersion_FlagsCompromised()
    {
        // Duplicate v0
        var dupAgg = Guid.NewGuid();
        var dupDocs = BuildValidChain(dupAgg, 1);
        var dupTs = dupDocs[0].TimestampUtc.AddSeconds(1);
        var dupEventType = dupDocs[0].EventType;
        var dupSecondHash = EventHashCalculator.ComputeHash(
            dupDocs[0].EventHash, dupAgg, 0, dupEventType, "{\"title\":\"dup-v0\"}", dupTs);
        dupDocs.Add(new StoredEventDocument
        {
            Id = ObjectId.GenerateNewId(),
            AggregateId = dupAgg,
            Version = 0,
            EventType = dupEventType,
            Payload = "{\"title\":\"dup-v0\"}",
            TimestampUtc = dupTs,
            PreviousHash = dupDocs[0].EventHash,
            EventHash = dupSecondHash
        });

        var dupResult = EventChainVerifier.Verify(dupDocs);
        Assert.That(dupResult.IsValid, Is.False);
        Assert.That(dupResult.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(dupResult.CompromisedEvents[0].AggregateId, Is.EqualTo(dupAgg));
        Assert.That(dupResult.CompromisedEvents[0].Version, Is.EqualTo(0));

        // Negative initial version (-1)
        var negAgg = Guid.NewGuid();
        var negHash = EventHashCalculator.ComputeHash(
            EventHashCalculator.GenesisHash, negAgg, -1, dupEventType, "{\"title\":\"neg\"}", dupTs);
        var negResult = EventChainVerifier.Verify([
            new StoredEventDocument
            {
                Id = ObjectId.GenerateNewId(),
                AggregateId = negAgg,
                Version = -1,
                EventType = dupEventType,
                Payload = "{\"title\":\"neg\"}",
                TimestampUtc = dupTs,
                PreviousHash = EventHashCalculator.GenesisHash,
                EventHash = negHash
            }
        ]);
        Assert.That(negResult.IsValid, Is.False);
        Assert.That(negResult.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(negResult.CompromisedEvents[0].AggregateId, Is.EqualTo(negAgg));
        Assert.That(negResult.CompromisedEvents[0].Version, Is.EqualTo(-1));

        // Non-zero initial version (v1 without v0)
        var nonZeroAgg = Guid.NewGuid();
        var nonZeroHash = EventHashCalculator.ComputeHash(
            EventHashCalculator.GenesisHash, nonZeroAgg, 1, dupEventType, "{\"title\":\"v1\"}", dupTs);
        var nonZeroResult = EventChainVerifier.Verify([
            new StoredEventDocument
            {
                Id = ObjectId.GenerateNewId(),
                AggregateId = nonZeroAgg,
                Version = 1,
                EventType = dupEventType,
                Payload = "{\"title\":\"v1\"}",
                TimestampUtc = dupTs,
                PreviousHash = EventHashCalculator.GenesisHash,
                EventHash = nonZeroHash
            }
        ]);
        Assert.That(nonZeroResult.IsValid, Is.False);
        Assert.That(nonZeroResult.CompromisedEvents, Has.Count.EqualTo(1));
        Assert.That(nonZeroResult.CompromisedEvents[0].AggregateId, Is.EqualTo(nonZeroAgg));
        Assert.That(nonZeroResult.CompromisedEvents[0].Version, Is.EqualTo(1));
    }

    [Test]
    public async Task InMemoryEventStore_ConcurrentWritesAndVerification_RemainsValid()
    {
        var store = new InMemoryEventStore();
        var aggregateIds = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();

        var writeTasks = aggregateIds.SelectMany(aggId =>
            Enumerable.Range(0, 5).Select(async round =>
            {
                try
                {
                    await store.SaveEventsAsync(
                        aggId,
                        [new TestDomainEvent($"concurrent-{round}")],
                        expectedVersion: round - 1);
                }
                catch (ConcurrencyException)
                {
                    // Expected if threads race on expectedVersion
                }
            }));

        var verifyTasks = Enumerable.Range(0, 6).Select(_ => store.VerifyIntegrityAsync());

        await Task.WhenAll(writeTasks);
        var midResults = await Task.WhenAll(verifyTasks);
        Assert.That(midResults.All(r => r.IsValid), Is.True);

        var finalResult = await store.VerifyIntegrityAsync();
        Assert.That(finalResult.IsValid, Is.True);
        Assert.That(finalResult.AggregatesChecked, Is.EqualTo(aggregateIds.Length));
        Assert.That(finalResult.TotalEventsChecked, Is.GreaterThanOrEqualTo(aggregateIds.Length));
        Assert.That(finalResult.VerifiedEvents, Is.EqualTo(finalResult.TotalEventsChecked));
        Assert.That(finalResult.CompromisedEvents, Is.Empty);
    }
}
