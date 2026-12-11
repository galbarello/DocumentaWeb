using System.Text.Json;
using Documenta.Console;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Storage;
using MongoDB.Driver;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class ConsoleCliTests
{
    private sealed class SampleCliEvent(string name) : Event
    {
        public string Name { get; } = name;
    }

    private sealed class RecordingEventStore(IEventStore inner) : IEventStore
    {
        public bool? LastAllowLegacyUnhashed { get; private set; }

        public Task SaveEventsAsync(
            Guid aggregateId,
            IEnumerable<Event> events,
            int expectedVersion,
            CancellationToken cancellationToken = default) =>
            inner.SaveEventsAsync(aggregateId, events, expectedVersion, cancellationToken);

        public Task<IReadOnlyList<Event>> GetEventsForAggregateAsync(
            Guid aggregateId,
            CancellationToken cancellationToken = default) =>
            inner.GetEventsForAggregateAsync(aggregateId, cancellationToken);

        public Task<IReadOnlyList<StoredEventEnvelope>> GetAllEventsAsync(
            CancellationToken cancellationToken = default) =>
            inner.GetAllEventsAsync(cancellationToken);

        public Task<IntegrityVerificationResult> VerifyIntegrityAsync(
            CancellationToken cancellationToken = default)
        {
            LastAllowLegacyUnhashed = false;
            return inner.VerifyIntegrityAsync(cancellationToken);
        }

        public Task<IntegrityVerificationResult> VerifyIntegrityAsync(
            bool allowLegacyUnhashed,
            CancellationToken cancellationToken = default)
        {
            LastAllowLegacyUnhashed = allowLegacyUnhashed;
            return inner.VerifyIntegrityAsync(allowLegacyUnhashed, cancellationToken);
        }
    }

    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [TestCaseSource(nameof(HelpCommandCases))]
    public async Task RunAsync_HelpAndEmptyArgs_ReturnZeroAndPrintUsage(string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await ConsoleApplication.RunAsync(
            args,
            stdout,
            stderr,
            storeFactory: (_, _, _) => throw new AssertionException("Store factory should not be called for help."),
            getEnv: _ => null);

        Assert.That(exitCode, Is.Zero);
        Assert.That(stderr.ToString(), Is.Empty);
        Assert.That(stdout.ToString(), Does.Contain("documenta verify-chain"));
        Assert.That(stdout.ToString(), Does.Contain("--allow-legacy"));
        Assert.That(stdout.ToString(), Does.Contain("--json"));
    }

    private static IEnumerable<string[]> HelpCommandCases()
    {
        yield return [];
        yield return ["-h"];
        yield return ["--help"];
        yield return ["documenta", "--help"];
        yield return ["verify-chain", "--help"];
        yield return ["documenta", "verify-chain", "-h"];
    }

    [Test]
    public async Task RunAsync_VerifyChain_ValidStore_HumanReadableAndJson_ReturnZero()
    {
        var store = new InMemoryEventStore();
        var aggregateId = Guid.NewGuid();
        await store.SaveEventsAsync(
            aggregateId,
            [new SampleCliEvent("first"), new SampleCliEvent("second")],
            expectedVersion: -1);

        // Human-readable mode
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain", "-c", "mongodb://localhost:27017"],
                stdout,
                stderr,
                storeFactory: (_, _, _) => store,
                getEnv: _ => null);

            Assert.That(exitCode, Is.Zero);
            Assert.That(stderr.ToString(), Is.Empty);
            var text = stdout.ToString();
            Assert.That(text, Does.Contain("Audit chain status: VALID"));
            Assert.That(text, Does.Contain("Total events checked: 2"));
            Assert.That(text, Does.Contain("Verified events: 2"));
        }

        // JSON mode with optional leading "documenta" token
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await ConsoleApplication.RunAsync(
                ["documenta", "verify-chain", "--connection", "mongodb://localhost:27017", "--json"],
                stdout,
                stderr,
                storeFactory: (_, _, _) => store,
                getEnv: _ => null);

            Assert.That(exitCode, Is.Zero);
            Assert.That(stderr.ToString(), Is.Empty);

            var parsed = JsonSerializer.Deserialize<IntegrityVerificationResult>(stdout.ToString(), WebJsonOptions);
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.IsValid, Is.True);
            Assert.That(parsed.TotalEventsChecked, Is.EqualTo(2));
            Assert.That(parsed.VerifiedEvents, Is.EqualTo(2));
            Assert.That(parsed.AggregatesChecked, Is.EqualTo(1));
            Assert.That(parsed.CompromisedEvents, Is.Empty);
        }
    }

    [Test]
    public async Task RunAsync_VerifyChain_TamperedStore_ReturnsOneAndOutputsCompromisedDetails()
    {
        var store = new InMemoryEventStore();
        var aggregateId = Guid.NewGuid();
        await store.SaveEventsAsync(
            aggregateId,
            [new SampleCliEvent("v0"), new SampleCliEvent("v1")],
            expectedVersion: -1);

        var targetDoc = store.GetStoredDocumentsSnapshot().Single(d => d.Version == 1);
        var originalHash = targetDoc.EventHash;
        targetDoc.Payload = "{\"name\":\"tampered-payload\"}";
        var recomputedExpectedHash = EventHashCalculator.ComputeHash(targetDoc);

        // Human-readable output
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain", "-c", "mongodb://localhost:27017"],
                stdout,
                stderr,
                storeFactory: (_, _, _) => store,
                getEnv: _ => null);

            Assert.That(exitCode, Is.EqualTo(1));
            Assert.That(stderr.ToString(), Is.Empty);
            var text = stdout.ToString();
            Assert.That(text, Does.Contain("Audit chain status: COMPROMISED"));
            Assert.That(text, Does.Contain(aggregateId.ToString("D")));
            Assert.That(text, Does.Contain("Version=v1"));
            Assert.That(text, Does.Contain(nameof(SampleCliEvent)));
            Assert.That(text, Does.Contain("Reason="));
            Assert.That(text, Does.Contain(recomputedExpectedHash));
            Assert.That(text, Does.Contain(originalHash));
        }

        // JSON output
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain", "-c", "mongodb://localhost:27017", "--json"],
                stdout,
                stderr,
                storeFactory: (_, _, _) => store,
                getEnv: _ => null);

            Assert.That(exitCode, Is.EqualTo(1));
            Assert.That(stderr.ToString(), Is.Empty);

            var parsed = JsonSerializer.Deserialize<IntegrityVerificationResult>(stdout.ToString(), WebJsonOptions);
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.IsValid, Is.False);
            Assert.That(parsed.CompromisedEvents, Has.Count.EqualTo(1));
            Assert.That(parsed.CompromisedEvents[0].AggregateId, Is.EqualTo(aggregateId));
            Assert.That(parsed.CompromisedEvents[0].Version, Is.EqualTo(1));
            Assert.That(parsed.CompromisedEvents[0].ExpectedHash, Is.EqualTo(recomputedExpectedHash));
            Assert.That(parsed.CompromisedEvents[0].ActualHash, Is.EqualTo(originalHash));
        }
    }

    [TestCaseSource(nameof(InvalidCliUsageCases))]
    public async Task RunAsync_InvalidUsageOrMissingConnection_ReturnsTwoAndWritesStderr(string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await ConsoleApplication.RunAsync(
            args,
            stdout,
            stderr,
            storeFactory: (_, _, _) => new InMemoryEventStore(),
            getEnv: _ => null);

        Assert.That(exitCode, Is.EqualTo(2));
        Assert.That(stderr.ToString(), Is.Not.Empty);
        Assert.That(stdout.ToString(), Is.Empty);
    }

    private static IEnumerable<string[]> InvalidCliUsageCases()
    {
        yield return ["unknown-cmd"];
        yield return ["documenta", "unknown-cmd"];
        yield return ["verify-chain"]; // missing connection string
        yield return ["verify-chain", "-c"]; // missing option value at end
        yield return ["verify-chain", "-c", "--json"]; // missing option value before another flag
        yield return ["verify-chain", "--connection="]; // empty inline value
        yield return ["verify-chain", "-c", "mongodb://localhost:27017", "--database="]; // empty inline database value
        yield return ["verify-chain", "-c", "mongodb://localhost:27017", "--collection="]; // empty inline collection value
        yield return ["verify-chain", "-c", "-d", "mydb"]; // missing connection value before -d flag
        yield return ["verify-chain", "-d"]; // missing database value
        yield return ["verify-chain", "--collection"]; // missing collection value
        yield return ["verify-chain", "-c", "mongodb://localhost:27017", "--unknown-flag"];
        yield return ["verify-chain", "-c", "mongodb://localhost:27017", "unexpected-arg"];
    }

    [Test]
    public async Task RunAsync_AllowLegacyFlag_ForwardsAllowLegacyUnhashedToStore()
    {
        var recordingStore = new RecordingEventStore(new InMemoryEventStore());

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain", "-c", "mongodb://localhost:27017"],
                stdout,
                stderr,
                storeFactory: (_, _, _) => recordingStore,
                getEnv: _ => null);

            Assert.That(exitCode, Is.Zero);
            Assert.That(recordingStore.LastAllowLegacyUnhashed, Is.False);
        }

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain", "-c", "mongodb://localhost:27017", "--allow-legacy"],
                stdout,
                stderr,
                storeFactory: (_, _, _) => recordingStore,
                getEnv: _ => null);

            Assert.That(exitCode, Is.Zero);
            Assert.That(recordingStore.LastAllowLegacyUnhashed, Is.True);
        }

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain", "-c", "mongodb://localhost:27017", "--allow-legacy", "--json"],
                stdout,
                stderr,
                storeFactory: (_, _, _) => recordingStore,
                getEnv: _ => null);

            Assert.That(exitCode, Is.Zero);
            Assert.That(stderr.ToString(), Is.Empty);
            Assert.That(recordingStore.LastAllowLegacyUnhashed, Is.True);

            var parsed = JsonSerializer.Deserialize<IntegrityVerificationResult>(stdout.ToString(), WebJsonOptions);
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.IsValid, Is.True);
        }
    }

    [Test]
    public async Task RunAsync_ConnectionDatabaseAndCollectionResolution_RespectsPriorityOrder()
    {
        string? capturedConn = null;
        string? capturedDb = null;
        string? capturedCollection = null;

        IEventStore CapturingFactory(string conn, string db, string col)
        {
            capturedConn = conn;
            capturedDb = db;
            capturedCollection = col;
            return new InMemoryEventStore();
        }

        // 1. CLI flags override env vars and URI database name
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var env = new Dictionary<string, string?>
            {
                ["ConnectionStrings__MongoDb"] = "mongodb://env-primary:27017/env_uri_db",
                ["MongoDb__DatabaseName"] = "env_db_override"
            };

            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain", "--connection=mongodb://cli-host:27017/cli_uri_db", "--database=cli_db", "--collection=custom_events"],
                stdout,
                stderr,
                CapturingFactory,
                key => env.GetValueOrDefault(key));

            Assert.That(exitCode, Is.Zero);
            Assert.That(capturedConn, Is.EqualTo("mongodb://cli-host:27017/cli_uri_db"));
            Assert.That(capturedDb, Is.EqualTo("cli_db"));
            Assert.That(capturedCollection, Is.EqualTo("custom_events"));
        }

        // 2. Env var priority: ConnectionStrings__MongoDb > DOCUMENTA_MONGODB_URI > MONGODB_URI; MongoDb__DatabaseName > DOCUMENTA_MONGODB_DATABASE
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var env = new Dictionary<string, string?>
            {
                ["ConnectionStrings__MongoDb"] = "mongodb://compose-mongo:27017/compose_db",
                ["DOCUMENTA_MONGODB_URI"] = "mongodb://documenta-env:27017/doc_db",
                ["MONGODB_URI"] = "mongodb://fallback-env:27017/fb_db",
                ["MongoDb__DatabaseName"] = "explicit_mongo_db",
                ["DOCUMENTA_MONGODB_DATABASE"] = "doc_env_db"
            };

            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain"],
                stdout,
                stderr,
                CapturingFactory,
                key => env.GetValueOrDefault(key));

            Assert.That(exitCode, Is.Zero);
            Assert.That(capturedConn, Is.EqualTo("mongodb://compose-mongo:27017/compose_db"));
            Assert.That(capturedDb, Is.EqualTo("explicit_mongo_db"));
            Assert.That(capturedCollection, Is.EqualTo("events"));
        }

        // 3. Fallback to DOCUMENTA_MONGODB_URI + DOCUMENTA_MONGODB_DATABASE
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var env = new Dictionary<string, string?>
            {
                ["DOCUMENTA_MONGODB_URI"] = "mongodb://documenta-env:27017/from_uri",
                ["MONGODB_URI"] = "mongodb://fallback-env:27017/fb_db",
                ["DOCUMENTA_MONGODB_DATABASE"] = "doc_env_db"
            };

            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain"],
                stdout,
                stderr,
                CapturingFactory,
                key => env.GetValueOrDefault(key));

            Assert.That(exitCode, Is.Zero);
            Assert.That(capturedConn, Is.EqualTo("mongodb://documenta-env:27017/from_uri"));
            Assert.That(capturedDb, Is.EqualTo("doc_env_db"));
        }

        // 4. Fallback to MONGODB_URI + URI database name
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var env = new Dictionary<string, string?>
            {
                ["MONGODB_URI"] = "mongodb://fallback-env:27017/uri_extracted_db"
            };

            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain"],
                stdout,
                stderr,
                CapturingFactory,
                key => env.GetValueOrDefault(key));

            Assert.That(exitCode, Is.Zero);
            Assert.That(capturedConn, Is.EqualTo("mongodb://fallback-env:27017/uri_extracted_db"));
            Assert.That(capturedDb, Is.EqualTo("uri_extracted_db"));
        }

        // 5. Fallback to default "documenta" database when URI omits database name
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var env = new Dictionary<string, string?>
            {
                ["MONGODB_URI"] = "mongodb://fallback-env:27017"
            };

            var exitCode = await ConsoleApplication.RunAsync(
                ["verify-chain"],
                stdout,
                stderr,
                CapturingFactory,
                key => env.GetValueOrDefault(key));

            Assert.That(exitCode, Is.Zero);
            Assert.That(capturedDb, Is.EqualTo("documenta"));
        }
    }

    [Test]
    public async Task RunAsync_MongoExceptionDuringVerification_ReturnsTwoAndWritesStderr()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await ConsoleApplication.RunAsync(
            ["verify-chain", "-c", "mongodb://localhost:27017"],
            stdout,
            stderr,
            storeFactory: (_, _, _) => throw new MongoException("Simulated connection timeout"),
            getEnv: _ => null);

        Assert.That(exitCode, Is.EqualTo(2));
        Assert.That(stderr.ToString(), Does.Contain("Simulated connection timeout"));
        Assert.That(stdout.ToString(), Is.Empty);
    }

    [Test]
    public async Task RunAsync_MongoConfigurationException_ReturnsTwoAndWritesStderr()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await ConsoleApplication.RunAsync(
            ["verify-chain", "-c", "not-a-valid-mongo-uri"],
            stdout,
            stderr,
            storeFactory: (_, _, _) => throw new MongoConfigurationException("Invalid connection string"),
            getEnv: _ => null);

        Assert.That(exitCode, Is.EqualTo(2));
        Assert.That(stderr.ToString(), Does.Contain("Invalid connection string"));
        Assert.That(stdout.ToString(), Is.Empty);
    }
}
