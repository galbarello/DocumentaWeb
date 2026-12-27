using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Auth;
using Documenta.Web.Components.Shared;
using Documenta.Web.Localization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class ReportSandboxTests
{
    private const string TenantId = "sandbox-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ContractorA = new(
        "bob", "Bob Builder", TenantId, "org-a", null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    [Test]
    public async Task ExecutePivotAsync_EnforcesContractorSandboxAndSchemaAllowlist()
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

        var now = DateTimeOffset.UtcNow;
        await bus.SendAsync(new SubmitCredentialCommand(
            Guid.NewGuid(), TenantId, "org-a", RuleSubjectScope.Worker, "w-a",
            "ART-NO-REP", "ka", "hexa", "a.pdf", "application/pdf", null,
            now.AddDays(-1), now.AddDays(30), HostAdmin));
        await bus.SendAsync(new SubmitCredentialCommand(
            Guid.NewGuid(), TenantId, "org-b", RuleSubjectScope.Worker, "w-b",
            "F931", "kb", "hexb", "b.pdf", "application/pdf", null,
            now.AddDays(-1), now.AddDays(30), HostAdmin));

        var sandbox = new ReportSandboxService(readStore);
        var asOf = DateTimeOffset.UtcNow.AddMinutes(1);

        // Contractor A only sees org-a
        var resA = await sandbox.ExecutePivotAsync(
            TenantId,
            ReportActorScope.Contractor("org-a"),
            new PivotQueryRequest(ReportDatasetKind.Credentials, ["ContractorOrg"], ["RuleCode"], ReportMeasureKind.Count, "Count", 30),
            asOf);

        Assert.That(resA.RowKeys, Is.EqualTo(new[] { "org-a" }));
        Assert.That(resA.GrandTotal, Is.EqualTo(1));

        // Cross-contractor filter is blocked
        var ex = Assert.ThrowsAsync<DomainError>(async () =>
            await sandbox.ExecutePivotAsync(
                TenantId,
                ReportActorScope.Contractor("org-a"),
                new PivotQueryRequest(ReportDatasetKind.Credentials, ["ContractorOrg"], [], ContractorOrgFilter: "org-b"),
                asOf));
        Assert.That(ex!.Name, Is.EqualTo("forbidden-cross-contractor-report"));

        // Unknown dimension is blocked
        var exDim = Assert.ThrowsAsync<DomainError>(async () =>
            await sandbox.ExecutePivotAsync(
                TenantId,
                ReportActorScope.HostWide(),
                new PivotQueryRequest(ReportDatasetKind.Credentials, ["ReviewedByDisplayName"], []),
                asOf));
        Assert.That(exDim!.Name, Is.EqualTo("invalid-pivot-query"));

        // ResolveReportScope maps ContractorAdmin cleanly
        var resolved = ContractorAnalyticsEndpoints.ResolveReportScope(ContractorA, TenantId);
        Assert.That(resolved.IsHostWide, Is.False);
        Assert.That(resolved.ContractorOrgId, Is.EqualTo("org-a"));
    }

    [Test]
    public void DocumentaPivotGrid_RendersMatrixAndSwitchesToFlatTable()
    {
        using var ctx = new BunitContext();
        var readStore = new InMemoryGatePassReadStore();
        ctx.Services.AddSingleton<IReportSandboxService>(new ReportSandboxService(readStore));
        ctx.Services.AddSingleton<IUiLocalizer, UiLocalizer>();

        var cut = ctx.Render<DocumentaPivotGrid>(p => p
            .Add(c => c.TenantId, TenantId)
            .Add(c => c.Scope, ReportActorScope.HostWide()));

        Assert.That(cut.Markup, Does.Contain("Self-Service Analytics Pivot Grid"));
        Assert.That(cut.Markup, Does.Contain("Export JSON"));

        // Open Fields panel and add a Row dimension
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Fields").Click();
        Assert.That(cut.Markup, Does.Contain("Available Fields (Drag)"));
        cut.FindAll("button").First(b => b.TextContent.Trim() == "+R").Click();

        // Open Options & Theme panel and switch to High Contrast + Fullscreen
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Options & Theme").Click();
        cut.Find("#pg-theme").Change("contrast");
        Assert.That(cut.Markup, Does.Contain("pivot-theme-contrast"));

        cut.FindAll("button").First(b => b.TextContent.Contains("Fullscreen")).Click();
        Assert.That(cut.Markup, Does.Contain("pivot-fullscreen"));

        cut.FindAll("button").First(b => b.TextContent.Contains("Flat Table")).Click();
        Assert.That(cut.Markup, Does.Contain("Showing rows"));
    }
}
