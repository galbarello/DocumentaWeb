using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using MongoDB.Driver;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class ExpiryAlertTests
{
    private const string TenantA = "acme-plant";
    private const string TenantB = "beta-refinery";

    private static readonly TenantActorContext HostAdminA = new(
        "alice", "Alice Chen", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ReviewerA = new(
        "bob", "Bob Martinez", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext ContractorApex = new(
        "contractor1", "Elena Rojas", null, "apex-contractors", null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    private static readonly TenantActorContext ContractorSolo = new(
        "solo1", "Carlos Mendez", null, "solo-mendez", null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin, GatePassRole.ContractorWorker });

    private static readonly TenantActorContext HostAdminB = new(
        "beta-admin", "Beta Admin", TenantB, null, null, [TenantB],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    [Test]
    public void ClassifyBucket_MapsAllThresholdBoundariesAccurately()
    {
        var now = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.That(ExpiryAlertEvaluator.ClassifyBucket(now.AddMinutes(-1), now), Is.EqualTo(ExpiryAlertBucket.Expired));
        Assert.That(ExpiryAlertEvaluator.ClassifyBucket(now, now), Is.EqualTo(ExpiryAlertBucket.Expired));
        Assert.That(ExpiryAlertEvaluator.ClassifyBucket(now.AddHours(12), now), Is.EqualTo(ExpiryAlertBucket.Days1));
        Assert.That(ExpiryAlertEvaluator.ClassifyBucket(now.AddDays(1), now), Is.EqualTo(ExpiryAlertBucket.Days1));
        Assert.That(ExpiryAlertEvaluator.ClassifyBucket(now.AddDays(5), now), Is.EqualTo(ExpiryAlertBucket.Days7));
        Assert.That(ExpiryAlertEvaluator.ClassifyBucket(now.AddDays(10), now), Is.EqualTo(ExpiryAlertBucket.Days14));
        Assert.That(ExpiryAlertEvaluator.ClassifyBucket(now.AddDays(25), now), Is.EqualTo(ExpiryAlertBucket.Days30));
        Assert.That(ExpiryAlertEvaluator.ClassifyBucket(now.AddDays(31), now), Is.Null);
    }

    [Test]
    public async Task SweepTenantAsync_DetectsDeduplicatesEscalatesAndAutoResolvesOnRenewal()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        new GatePassReadModelProjector(readStore).RegisterOn(bus);

        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore)).RegisterOn(bus);

        var alertStore = new InMemoryExpiryAlertStore();
        var evaluator = new ExpiryAlertEvaluator(readStore, alertStore);

        var t0 = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

        // Register org + equipment with operational cert expiring in 20 days
        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantA, "apex-contractors", "Apex LLC", "TAX-1", false,
            ["plant-north"], t0.AddDays(-30), t0.AddDays(200), HostAdminA));

        var ladderId = Guid.NewGuid();
        await bus.SendAsync(new RegisterEquipmentCommand(
            ladderId, TenantA, "apex-contractors", "Automated Ladder", "SN-42", "Ladder #L-42",
            ["automated-ladder"], ContractorApex));

        var cred1 = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            cred1, TenantA, "apex-contractors", RuleSubjectScope.Equipment, ladderId.ToString(),
            "LADDER-OPS-CERT", "tenants/acme-plant/lad1.pdf", "aaa", "lad1.pdf", "application/pdf", "P1",
            t0.AddDays(-340), t0.AddDays(20), ContractorApex));
        await bus.SendAsync(new ApproveCredentialCommand(cred1, TenantA, 0, t0.AddDays(20), "OK", ReviewerA));

        // 1. Initial sweep -> detects Days30 alert
        var sweep1 = await evaluator.SweepTenantAsync(TenantA, t0);
        Assert.That(sweep1.ActiveAlertsCount, Is.EqualTo(1));
        Assert.That(sweep1.NewAlertsCount, Is.EqualTo(1));
        var alerts1 = await alertStore.GetAlertsAsync(TenantA);
        Assert.That(alerts1, Has.Count.EqualTo(1));
        Assert.That(alerts1[0].Bucket, Is.EqualTo(ExpiryAlertBucket.Days30));
        Assert.That(alerts1[0].SubjectLabel, Is.EqualTo("Ladder #L-42"));

        // 2. Acknowledge alert + re-sweep at same time -> deduplicated and acknowledgement preserved
        await evaluator.AcknowledgeAsync(TenantA, alerts1[0].Id, ContractorApex);
        var sweep2 = await evaluator.SweepTenantAsync(TenantA, t0.AddHours(1));
        Assert.That(sweep2.NewAlertsCount, Is.EqualTo(0));
        Assert.That(await alertStore.GetAlertsAsync(TenantA, includeAcknowledged: false), Is.Empty);
        Assert.That(await alertStore.GetAlertsAsync(TenantA, includeAcknowledged: true), Has.Count.EqualTo(1));

        // 3. Time advances 15 days (5 days left -> escalates from Days30 to Days7 unacknowledged!)
        var sweep3 = await evaluator.SweepTenantAsync(TenantA, t0.AddDays(15));
        Assert.That(sweep3.ActiveAlertsCount, Is.EqualTo(1));
        Assert.That(sweep3.NewAlertsCount, Is.EqualTo(1));
        Assert.That(sweep3.ResolvedAlertsCount, Is.EqualTo(1));
        var alerts3 = await alertStore.GetAlertsAsync(TenantA, includeAcknowledged: false);
        Assert.That(alerts3.Single().Bucket, Is.EqualTo(ExpiryAlertBucket.Days7));

        // 4. Renew credential with 180-day expiry -> sweep auto-resolves alert
        var cred2 = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            cred2, TenantA, "apex-contractors", RuleSubjectScope.Equipment, ladderId.ToString(),
            "LADDER-OPS-CERT", "tenants/acme-plant/lad2.pdf", "bbb", "lad2.pdf", "application/pdf", "P2",
            t0.AddDays(15), t0.AddDays(195), ContractorApex));
        await bus.SendAsync(new ApproveCredentialCommand(cred2, TenantA, 0, t0.AddDays(195), "Renewed", ReviewerA));

        var sweep4 = await evaluator.SweepTenantAsync(TenantA, t0.AddDays(15));
        Assert.That(sweep4.ActiveAlertsCount, Is.EqualTo(0));
        Assert.That(sweep4.ResolvedAlertsCount, Is.EqualTo(1));
        Assert.That(await alertStore.GetAlertsAsync(TenantA, includeAcknowledged: true), Is.Empty);
    }

    [Test]
    public async Task AcknowledgeAsync_EnforcesTenantAndContractorOrgAuthorization()
    {
        var readStore = new InMemoryGatePassReadStore();
        var alertStore = new InMemoryExpiryAlertStore();
        var evaluator = new ExpiryAlertEvaluator(readStore, alertStore);

        var now = DateTimeOffset.UtcNow;
        var alert = new ExpiryAlertRecord(
            Guid.NewGuid(),
            ExpiryAlertEvaluator.BuildAlertKey(TenantA, RuleSubjectScope.Worker, Guid.NewGuid().ToString(), "WORK-AT-HEIGHT-INS", ExpiryAlertBucket.Days7),
            TenantA, "apex-contractors", RuleSubjectScope.Worker, Guid.NewGuid().ToString(), "Juan Perez",
            "WORK-AT-HEIGHT-INS", now.AddDays(5), 5, ExpiryAlertBucket.Days7, now, now);
        await alertStore.UpsertActiveAsync(alert);

        // Cross-tenant admin rejected
        var crossTenant = Assert.ThrowsAsync<DomainError>(() =>
            evaluator.AcknowledgeAsync(TenantA, alert.Id, HostAdminB));
        Assert.That(crossTenant!.Name, Is.EqualTo("tenant-forbidden"));

        // Different contractor org in same tenant rejected
        var crossOrg = Assert.ThrowsAsync<DomainError>(() =>
            evaluator.AcknowledgeAsync(TenantA, alert.Id, ContractorSolo));
        Assert.That(crossOrg!.Name, Is.EqualTo("tenant-forbidden"));

        // Owning contractor admin succeeds
        var acked = await evaluator.AcknowledgeAsync(TenantA, alert.Id, ContractorApex);
        Assert.That(acked.IsAcknowledged, Is.True);
        Assert.That(acked.AcknowledgedByActorId, Is.EqualTo("contractor1"));
    }

    [Test]
    [Explicit("Requires a running MongoDB instance at mongodb://localhost:27017")]
    [Category("Integration")]
    public async Task MongoExpiryAlertStore_PersistsDeduplicatesAndAcknowledgesInMongo()
    {
        var connectionString = Environment.GetEnvironmentVariable("DOCUMENTA_MONGODB_URI") ?? "mongodb://localhost:27017";
        var dbName = $"documenta_alerts_it_{Guid.NewGuid():N}";
        var client = new MongoClient(connectionString);
        var db = client.GetDatabase(dbName);

        try
        {
            var store = new MongoExpiryAlertStore(db);
            await store.EnsureIndexesAsync();

            var now = DateTimeOffset.UtcNow;
            var key = ExpiryAlertEvaluator.BuildAlertKey(TenantA, RuleSubjectScope.Equipment, "eq-1", "LADDER-OPS-CERT", ExpiryAlertBucket.Days14);
            var alert = new ExpiryAlertRecord(
                Guid.NewGuid(), key, TenantA, "apex-contractors", RuleSubjectScope.Equipment,
                "eq-1", "Ladder #42", "LADDER-OPS-CERT", now.AddDays(10), 10, ExpiryAlertBucket.Days14, now, now);

            Assert.That(await store.UpsertActiveAsync(alert), Is.True);
            Assert.That(await store.UpsertActiveAsync(alert with { Id = Guid.NewGuid(), DaysRemaining = 9 }), Is.False);

            var fetched = await store.GetAlertsAsync(TenantA);
            Assert.That(fetched, Has.Count.EqualTo(1));
            Assert.That(fetched[0].Id, Is.EqualTo(alert.Id));
            Assert.That(fetched[0].DaysRemaining, Is.EqualTo(9));

            var acked = await store.AcknowledgeAsync(TenantA, alert.Id, "bob", now.AddMinutes(5));
            Assert.That(acked, Is.Not.Null);
            Assert.That(acked!.IsAcknowledged, Is.True);
            Assert.That(await store.GetAlertsAsync(TenantA, includeAcknowledged: false), Is.Empty);
            Assert.That(await store.GetAlertsAsync(TenantA, includeAcknowledged: true), Has.Count.EqualTo(1));

            var removed = await store.RemoveInactiveForTenantAsync(TenantA, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            Assert.That(removed, Is.EqualTo(1));
        }
        finally
        {
            await client.DropDatabaseAsync(dbName);
        }
    }
}
