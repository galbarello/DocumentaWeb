using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Web.Auth;
using Documenta.Web.Components.Pages;
using Documenta.Web.Localization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class SavedReportStoreTests
{
    private const string TenantId = "saved-plant";

    private static readonly TenantActorContext ContractorA = new(
        "bob", "Bob Builder", TenantId, "org-a", null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    [Test]
    public async Task SavedReportStore_IsolatesContractorReportsAndBlocksCrossOrgDelete()
    {
        var store = new InMemorySavedReportStore();
        var hostReport = new SavedReportDefinition(
            Guid.NewGuid(), TenantId, SavedReportOwnerScope.Host, null, "alice",
            "Host Only", ReportDatasetKind.Credentials, ["ContractorOrg"], ["Status"],
            ReportMeasureKind.Count, "Count", 30, true, false, DateTimeOffset.UtcNow);
        var orgAReport = new SavedReportDefinition(
            Guid.NewGuid(), TenantId, SavedReportOwnerScope.Contractor, "org-a", "bob",
            "Org A Custom", ReportDatasetKind.Credentials, ["RuleCode"], ["Status"],
            ReportMeasureKind.Count, "Count", 30, true, false, DateTimeOffset.UtcNow);
        var orgBReport = new SavedReportDefinition(
            Guid.NewGuid(), TenantId, SavedReportOwnerScope.Contractor, "org-b", "carol",
            "Org B Secret", ReportDatasetKind.Credentials, ["RuleCode"], ["Status"],
            ReportMeasureKind.Count, "Count", 30, true, false, DateTimeOffset.UtcNow);

        await store.SaveAsync(hostReport);
        await store.SaveAsync(orgAReport);
        await store.SaveAsync(orgBReport);

        var listA = await store.ListForScopeAsync(TenantId, ReportActorScope.Contractor("org-a"), "bob");
        Assert.That(listA.Count(r => r.IsPreset), Is.EqualTo(4));
        Assert.That(listA.Any(r => r.Name == "Org A Custom"), Is.True);
        Assert.That(listA.Any(r => r.Name == "Org B Secret"), Is.False);
        Assert.That(listA.Any(r => r.Name == "Host Only"), Is.False);

        var ex = Assert.ThrowsAsync<DomainError>(async () =>
            await store.DeleteAsync(TenantId, orgBReport.Id, ReportActorScope.Contractor("org-a"), "bob"));
        Assert.That(ex!.Name, Is.EqualTo("forbidden-saved-report"));

        var presetEx = Assert.ThrowsAsync<DomainError>(async () =>
        {
            await store.SaveAsync(listA[0]);
            await store.DeleteAsync(TenantId, listA[0].Id, ReportActorScope.Contractor("org-a"), "bob");
        });
        Assert.That(presetEx!.Name, Is.EqualTo("forbidden-saved-report"));
    }

    [Test]
    public void ContractorReportsPage_RendersPresetsAndSavesCustomReport()
    {
        using var ctx = new BunitContext();
        var readStore = new InMemoryGatePassReadStore();
        var savedStore = new InMemorySavedReportStore();

        ctx.Services.AddSingleton<IGatePassReadStore>(readStore);
        ctx.Services.AddSingleton<IReportSandboxService>(new ReportSandboxService(readStore));
        ctx.Services.AddSingleton<ISavedReportStore>(savedStore);
        ctx.Services.AddSingleton<IUiLocalizer, UiLocalizer>();
        ctx.Services.AddSingleton<ICurrentActorService>(new StaticCurrentActorService(
            new ActorContext("bob", "Bob Builder", DocumentRole.Editor),
            true,
            ContractorA));

        var cut = ctx.Render<ContractorReports>();
        Assert.That(cut.Markup, Does.Contain("My Credentials by Rule &amp; Status"));

        cut.Find("input[type='text']").Change("My Saved Slice");
        cut.FindAll("button").First(b => b.TextContent.Contains("Save Report")).Click();
        Assert.That(cut.Markup, Does.Contain("My Saved Slice"));
    }
}
