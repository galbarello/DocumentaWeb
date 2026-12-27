using CsCheck;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using NUnit.Framework;

namespace Documenta.Tests.PropertyBased;

[TestFixture]
public class ReportSandboxPropertyTests
{
    [Test]
    public void PivotAggregation_SumAndPctOfTotal_ConserveTotalsAcrossRandomCredentials()
    {
        var orgs = new[] { "org-a", "org-b", "org-c" };
        var rules = new[] { "ART-NO-REP", "F931", "F30" };

        Gen.Select(
                Gen.Int[0, 2].Array[1, 12],
                Gen.Int[0, 2].Array[1, 12])
            .Sample(t =>
            {
                var (orgIdx, ruleIdx) = t;
                var n = Math.Min(orgIdx.Length, ruleIdx.Length);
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

                var actor = new TenantActorContext("adm", "Admin", "pbt-pivot", null, null, ["pbt-pivot"],
                    new HashSet<GatePassRole> { GatePassRole.HostAdmin });
                var now = DateTimeOffset.UtcNow;

                for (var i = 0; i < n; i++)
                {
                    bus.SendAsync(new SubmitCredentialCommand(
                        Guid.NewGuid(), "pbt-pivot", orgs[orgIdx[i]], RuleSubjectScope.Worker, $"w-{i}",
                        rules[ruleIdx[i]], $"k-{i}", "hex", "f.pdf", "application/pdf", null,
                        now.AddDays(-2), now.AddDays(30), actor)).GetAwaiter().GetResult();
                }

                var sandbox = new ReportSandboxService(readStore);
                var countRes = sandbox.ExecutePivotAsync(
                    "pbt-pivot",
                    ReportActorScope.HostWide(),
                    new PivotQueryRequest(ReportDatasetKind.Credentials, ["ContractorOrg"], ["RuleCode"], ReportMeasureKind.Count, "Count", 30),
                    DateTimeOffset.UtcNow.AddMinutes(1)).GetAwaiter().GetResult();

                Assert.That(countRes.Cells.Count, Is.LessThanOrEqualTo(ReportSandboxService.MaxPivotCells));
                Assert.That(countRes.Cells.Values.Sum(), Is.EqualTo(n));
                Assert.That(countRes.GrandTotal, Is.EqualTo(n));

                var pctRes = sandbox.ExecutePivotAsync(
                    "pbt-pivot",
                    ReportActorScope.HostWide(),
                    new PivotQueryRequest(ReportDatasetKind.Credentials, ["ContractorOrg"], ["RuleCode"], ReportMeasureKind.PctOfTotal, "Count", 30),
                    DateTimeOffset.UtcNow.AddMinutes(1)).GetAwaiter().GetResult();

                Assert.That(pctRes.Cells.Values.Sum(), Is.EqualTo(100.0).Within(0.25));
            }, iter: 30);
    }
}
