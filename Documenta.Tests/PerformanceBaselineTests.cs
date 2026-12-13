using System.Diagnostics;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
[Category("Performance")]
public sealed class PerformanceBaselineTests
{
    private static readonly TenantActorContext HostAdmin = new(
        "alice",
        "Alice Chen",
        "perf-tenant",
        null,
        null,
        ["perf-tenant"],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext Reviewer = new(
        "bob",
        "Bob Martinez",
        "perf-tenant",
        null,
        null,
        ["perf-tenant"],
        new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext GateActor = new(
        "gate1",
        "Diego Morales",
        "perf-tenant",
        null,
        "plant-north",
        ["perf-tenant"],
        new HashSet<GatePassRole> { GatePassRole.GateController });

    [Test]
    public async Task ClearanceEvaluator_ThroughputAndAllocationBaseline()
    {
        var (_, _, evaluator, _, workerId, _) = await BuildSeededHarnessAsync();

        // Warmup
        for (var i = 0; i < 10; i++)
        {
            var w = await evaluator.EvaluateWorkerAsync("perf-tenant", workerId, "plant-north");
            Assert.That(w.IsGranted, Is.True);
        }

        const int iterations = 500;
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();

        for (var i = 0; i < iterations; i++)
        {
            var decision = await evaluator.EvaluateWorkerAsync("perf-tenant", workerId, "plant-north");
            Assert.That(decision.IsGranted, Is.True);
        }

        sw.Stop();
        var allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        var opsPerSec = iterations / Math.Max(sw.Elapsed.TotalSeconds, 0.0001);
        var bytesPerOp = allocBytes / iterations;

        TestContext.Out.WriteLine(
            $"[PERF] ClearanceEvaluator.EvaluateWorkerAsync: {opsPerSec:F1} ops/s | {sw.Elapsed.TotalMilliseconds / iterations:F3} ms/op | {bytesPerOp} B/op");

        Assert.That(opsPerSec, Is.GreaterThan(50.0), "Clearance evaluation throughput dropped below baseline floor.");
    }

    [Test]
    public async Task GateQrTokenService_VerifyEs256_ThroughputAndAllocationBaseline()
    {
        var (_, _, _, tokenService, _, signedToken) = await BuildSeededHarnessAsync();

        // Warmup
        for (var i = 0; i < 5; i++)
        {
            var v = await tokenService.VerifyTokenAsync("perf-tenant", signedToken);
            Assert.That(v.IsValid, Is.True);
        }

        const int iterations = 200;
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();

        for (var i = 0; i < iterations; i++)
        {
            var verified = await tokenService.VerifyTokenAsync("perf-tenant", signedToken);
            Assert.That(verified.IsValid, Is.True);
        }

        sw.Stop();
        var allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        var opsPerSec = iterations / Math.Max(sw.Elapsed.TotalSeconds, 0.0001);
        var bytesPerOp = allocBytes / iterations;

        TestContext.Out.WriteLine(
            $"[PERF] GateQrTokenService.VerifyTokenAsync: {opsPerSec:F1} ops/s | {sw.Elapsed.TotalMilliseconds / iterations:F3} ms/op | {bytesPerOp} B/op");

        Assert.That(opsPerSec, Is.GreaterThan(25.0), "ES256 QR verification throughput dropped below baseline floor.");
    }

    [Test]
    public async Task GateCheckService_OnlineScan_ThroughputAndAllocationBaseline()
    {
        var (_, gateService, _, _, _, signedToken) = await BuildSeededHarnessAsync();

        // Warmup
        for (var i = 0; i < 3; i++)
        {
            var r = await gateService.ScanAsync(
                "perf-tenant",
                new GateScanRequest(signedToken, "plant-north", "gate-1", GateDirection.Entry, Guid.NewGuid()),
                GateActor);
            Assert.That(r.IsGranted, Is.True);
        }

        const int iterations = 150;
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();

        for (var i = 0; i < iterations; i++)
        {
            var res = await gateService.ScanAsync(
                "perf-tenant",
                new GateScanRequest(signedToken, "plant-north", $"gate-{(i % 4) + 1}", i % 2 == 0 ? GateDirection.Entry : GateDirection.Exit, Guid.NewGuid()),
                GateActor);
            Assert.That(res.IsGranted, Is.True);
        }

        sw.Stop();
        var allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        var opsPerSec = iterations / Math.Max(sw.Elapsed.TotalSeconds, 0.0001);
        var bytesPerOp = allocBytes / iterations;

        TestContext.Out.WriteLine(
            $"[PERF] GateCheckService.ScanAsync (in-memory ES): {opsPerSec:F1} scans/s | {sw.Elapsed.TotalMilliseconds / iterations:F3} ms/scan | {bytesPerOp} B/scan");

        Assert.That(opsPerSec, Is.GreaterThan(20.0), "GateCheckService.ScanAsync throughput dropped below baseline floor.");
    }

    [Test]
    public void EventHashCalculator_ComputeHash_ThroughputBaseline()
    {
        var aggId = Guid.NewGuid();
        var now = EventHashCalculator.NormalizeTimestampUtc(DateTimeOffset.UtcNow);
        const string payload = """{"scanId":"11111111-1111-1111-1111-111111111111","outcome":"GRANTED","siteId":"plant-north"}""";
        var prevHash = EventHashCalculator.GenesisHash;

        // Warmup
        for (var i = 0; i < 50; i++)
        {
            prevHash = EventHashCalculator.ComputeHash(prevHash, aggId, i, "GateAccessCheckedEvent", payload, now);
        }

        const int iterations = 5000;
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();

        for (var i = 0; i < iterations; i++)
        {
            prevHash = EventHashCalculator.ComputeHash(prevHash, aggId, i + 50, "GateAccessCheckedEvent", payload, now);
        }

        sw.Stop();
        var allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        var opsPerSec = iterations / Math.Max(sw.Elapsed.TotalSeconds, 0.0001);
        var bytesPerOp = allocBytes / iterations;

        TestContext.Out.WriteLine(
            $"[PERF] EventHashCalculator.ComputeHash: {opsPerSec:F1} hashes/s | {sw.Elapsed.TotalMilliseconds / iterations:F4} ms/hash | {bytesPerOp} B/hash");

        Assert.That(prevHash, Has.Length.EqualTo(64));
        Assert.That(opsPerSec, Is.GreaterThan(1000.0), "Event hash chain throughput dropped below baseline floor.");
    }

    private static async Task<(
        InMemoryEventStore EventStore,
        GateCheckService GateService,
        ClearanceEvaluator Evaluator,
        GateQrTokenService TokenService,
        Guid WorkerId,
        string SignedQrToken)> BuildSeededHarnessAsync()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        var keyStore = new InMemoryTenantSigningKeyStore();
        var projector = new GatePassReadModelProjector(readStore);
        projector.RegisterOn(bus);

        var gpHandlers = new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore));
        gpHandlers.RegisterOn(bus);

        var gateHandlers = new GateCheckCommandHandlers(new Repository<GateCheckAggregate>(eventStore));
        gateHandlers.RegisterOn(bus);

        var evaluator = new ClearanceEvaluator(readStore);
        var tokenService = new GateQrTokenService(keyStore, readStore, evaluator);
        var gateService = new GateCheckService(bus, readStore, evaluator, tokenService, eventStore);

        var now = DateTimeOffset.UtcNow;
        var profileId = Guid.NewGuid();
        await bus.SendAsync(new CreateComplianceProfileCommand(profileId, "perf-tenant", "base-entry", "Base Entry", "Baseline", HostAdmin));
        await bus.SendAsync(new AddComplianceRuleCommand(profileId, "perf-tenant", 0, "GEN-LIABILITY-INS", "GL Insurance", RuleSubjectScope.ContractorOrg, true, 30, true, HostAdmin));
        await bus.SendAsync(new AddComplianceRuleCommand(profileId, "perf-tenant", 1, "GOV-ID-CHECK", "Gov ID", RuleSubjectScope.Worker, false, 0, true, HostAdmin));

        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), "perf-tenant", "perf-org", "Perf Org LLC", "TAX-1", false, ["plant-north"], now.AddDays(-10), now.AddDays(180), HostAdmin));

        var glId = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            glId, "perf-tenant", "perf-org", RuleSubjectScope.ContractorOrg, "perf-org", "GEN-LIABILITY-INS",
            "tenants/perf-tenant/gl.pdf", new string('a', 64), "gl.pdf", "application/pdf", "GL-1", now.AddDays(-5), now.AddDays(180), HostAdmin));
        await bus.SendAsync(new ApproveCredentialCommand(glId, "perf-tenant", 0, now.AddDays(180), "OK", Reviewer));

        // Add 25 workers with credentials in the same org to realistically reflect org-level credential volume
        Guid targetWorkerId = Guid.Empty;
        for (var i = 0; i < 25; i++)
        {
            var wid = Guid.NewGuid();
            if (i == 0)
            {
                targetWorkerId = wid;
            }

            await bus.SendAsync(new RegisterWorkerCommand(
                wid, "perf-tenant", "perf-org", $"Perf Worker {i}", $"ID-{i:000}", ["base-entry"], null, HostAdmin));

            var credId = Guid.NewGuid();
            await bus.SendAsync(new SubmitCredentialCommand(
                credId, "perf-tenant", "perf-org", RuleSubjectScope.Worker, wid.ToString(), "GOV-ID-CHECK",
                $"tenants/perf-tenant/w-{i}.pdf", new string('b', 64), $"w-{i}.pdf", "application/pdf", $"ID-{i}", now.AddDays(-2), null, HostAdmin));
            await bus.SendAsync(new ApproveCredentialCommand(credId, "perf-tenant", 0, null, "OK", Reviewer));
        }

        var qr = await tokenService.IssueWorkerQrTokenAsync("perf-tenant", targetWorkerId, "plant-north");
        return (eventStore, gateService, evaluator, tokenService, targetWorkerId, qr.Token);
    }
}
