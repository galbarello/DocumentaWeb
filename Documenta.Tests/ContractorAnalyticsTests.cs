using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Auth;
using Documenta.Web.Components.Pages;
using Documenta.Web.Localization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class ContractorAnalyticsTests
{
    private const string TenantId = "analytics-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static (InMemoryGatePassReadStore ReadStore, InMemoryProjectionEpochStore EpochStore, ContractorAnalyticsService Analytics, InMemoryBus Bus) CreateFixture()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        var epochStore = new InMemoryProjectionEpochStore();
        new GatePassReadModelProjector(readStore, epochStore).RegisterOn(bus);
        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore)).RegisterOn(bus);

        var clearance = new ClearanceEvaluator(readStore);
        var analytics = new ContractorAnalyticsService(readStore, clearance);
        return (readStore, epochStore, analytics, bus);
    }

    [Test]
    public async Task BuildReportAsync_EmptyTenant_ReturnsZeroSafeSummary()
    {
        var (_, _, analytics, _) = CreateFixture();
        var report = await analytics.BuildReportAsync(TenantId, windowDays: 30);

        Assert.That(report.Summary.TotalContractors, Is.EqualTo(0));
        Assert.That(report.Summary.FleetReadinessPct, Is.EqualTo(100.0));
        Assert.That(report.Summary.GateDenialPct, Is.EqualTo(0.0));
        Assert.That(report.Contractors, Is.Empty);
    }

    [Test]
    public async Task BuildReportAsync_ComputesKpisScorecardAndSafeCsv()
    {
        var (readStore, epochStore, analytics, bus) = CreateFixture();
        var now = DateTimeOffset.UtcNow;

        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, "org-risk", "=Risky Builders", "30-71234567-9",
            false, ["plant-a"], null, null, HostAdmin));

        var workerId = Guid.NewGuid();
        await bus.SendAsync(new RegisterWorkerCommand(
            workerId, TenantId, "org-risk", "Juan Perez", "30111222",
            ["HIGH-RISK"], null, HostAdmin));

        var credId = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            credId, TenantId, "org-risk", RuleSubjectScope.Worker, workerId.ToString(),
            "ART-NO-REP", "k1", "abc", "art.pdf", "application/pdf", null,
            now.AddDays(-5), now.AddDays(5), HostAdmin));

        await bus.SendAsync(new RejectCredentialCommand(
            credId, TenantId, 0, "Missing clause", HostAdmin));

        await readStore.ApplyEventAsync(new GateAccessCheckedEvent
        {
            ScanId = Guid.NewGuid(),
            TenantId = TenantId,
            SiteId = "plant-a",
            GateId = "gate-1",
            Direction = GateDirection.Entry,
            SubjectScope = RuleSubjectScope.Worker,
            SubjectId = workerId.ToString(),
            SubjectLabel = "Juan Perez",
            ContractorOrgId = "org-risk",
            BadgeVersion = 1,
            SignatureValid = true,
            Outcome = "Denied",
            IsOfflineSync = false,
            HasDiscrepancy = false,
            DiscrepancyReasons = [],
            Deficiencies = [new ClearanceDeficiency("ART-NO-REP", "ART", RuleSubjectScope.Worker, "Rejected")],
            Warnings = [],
            ActorId = "guard",
            ActorDisplayName = "Guard",
            OccurredAtUtc = now.AddHours(-2)
        });

        var report = await analytics.BuildReportAsync(TenantId, windowDays: 30, asOfUtc: DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.That(report.Summary.TotalContractors, Is.EqualTo(1));
        Assert.That(report.Summary.GateDenialPct, Is.EqualTo(100.0));
        Assert.That(report.Summary.FirstPassApprovalPct, Is.EqualTo(0.0));
        Assert.That(report.TopFailingRules, Has.Count.EqualTo(1));
        Assert.That(report.TopFailingRules[0].RuleCode, Is.EqualTo("ART-NO-REP"));
        Assert.That(report.Contractors[0].CompositeRiskScore, Is.EqualTo(55.0));
        Assert.That(report.Contractors[0].RiskGrade, Is.EqualTo("C"));

        var csv = ContractorAnalyticsService.ToCsv(report);
        Assert.That(csv, Does.Contain("'=Risky Builders"));

        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IProjectionEpochStore>(epochStore)
            .BuildServiceProvider();
        var ctx1 = new DefaultHttpContext { RequestServices = services };
        var r1 = await ProjectionETagHelper.ExecuteWithETagAsync(ctx1, TenantId, "r1:30:*:full", () => Task.FromResult(report));
        await r1.ExecuteAsync(ctx1);
        var etag = ctx1.Response.Headers.ETag.ToString();
        Assert.That(etag, Is.Not.Empty);

        var ctx2 = new DefaultHttpContext { RequestServices = services };
        ctx2.Request.Headers.IfNoneMatch = etag;
        var r2 = await ProjectionETagHelper.ExecuteWithETagAsync<TenantContractorAnalyticsReport>(
            ctx2, TenantId, "r1:30:*:full", () => throw new InvalidOperationException("Should short-circuit"));
        await r2.ExecuteAsync(ctx2);
        Assert.That(ctx2.Response.StatusCode, Is.EqualTo(StatusCodes.Status304NotModified));
    }

    [Test]
    public void HostReportsPage_RendersKpiCardsAndScorecard_ForAuthorizedHostAdmin()
    {
        using var ctx = new BunitContext();
        var (readStore, _, analytics, _) = CreateFixture();
        var catalog = new InMemoryPackageCatalogStore();
        var entStore = new InMemoryTenantEntitlementStore();
        entStore.UpsertAsync(new TenantEntitlementAssignment(TenantId, DefaultPackageCatalog.GrowthSku, [])).GetAwaiter().GetResult();
        var entitlements = new EntitlementEvaluator(catalog, entStore, new InMemoryTenantUsageMeter());

        ctx.Services.AddSingleton<IGatePassReadStore>(readStore);
        ctx.Services.AddSingleton(analytics);
        ctx.Services.AddSingleton<IReportSandboxService>(new ReportSandboxService(readStore));
        ctx.Services.AddSingleton<IEntitlementEvaluator>(entitlements);
        ctx.Services.AddSingleton<IUiLocalizer, UiLocalizer>();
        ctx.Services.AddSingleton<ICurrentActorService>(new StaticCurrentActorService(
            new ActorContext("alice", "Alice Chen", DocumentRole.Approver),
            true,
            HostAdmin));

        var cut = ctx.Render<HostReports>();
        Assert.That(cut.Markup, Does.Contain("Fleet Readiness"));
        Assert.That(cut.Markup, Does.Contain("Contractor Behavior Scorecard"));
    }
}
