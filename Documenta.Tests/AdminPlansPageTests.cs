using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Localization;
using Documenta.Web.Auth;
using Documenta.Web.Components.Pages;
using Documenta.Web.Localization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class AdminPlansPageTests
{
    private static (BunitContext Ctx, InMemoryPackageCatalogStore Catalog, InMemoryTenantEntitlementStore Store) CreateContext(bool isPlatformAdmin)
    {
        var ctx = new BunitContext();
        var catalog = new InMemoryPackageCatalogStore();
        var store = new InMemoryTenantEntitlementStore();
        var meter = new InMemoryTenantUsageMeter();
        var evaluator = new EntitlementEvaluator(catalog, store, meter);

        var roles = isPlatformAdmin
            ? new HashSet<GatePassRole> { GatePassRole.PlatformAdmin }
            : new HashSet<GatePassRole> { GatePassRole.HostAdmin };
        var tenantActor = new TenantActorContext("admin-1", "acme-plant", null, null, null, [], roles);
        var docActor = new ActorContext("admin-1", "admin-1", DocumentRole.Admin);

        ctx.Services.AddSingleton<IPackageCatalogStore>(catalog);
        ctx.Services.AddSingleton<ITenantEntitlementStore>(store);
        ctx.Services.AddSingleton<ITenantUsageMeter>(meter);
        ctx.Services.AddSingleton<IEntitlementEvaluator>(evaluator);
        ctx.Services.AddSingleton<ICurrentActorService>(new StaticCurrentActorService(docActor, isAuthenticated: true, tenantActor: tenantActor));
        ctx.Services.AddSingleton<IUiLocalizer>(new UiLocalizer());
        return (ctx, catalog, store);
    }

    [Test]
    public void AdminPlans_NonPlatformAdmin_ShowsForbiddenState()
    {
        var (ctx, _, _) = CreateContext(isPlatformAdmin: false);
        using (ctx)
        {
            var cut = ctx.Render<AdminPlans>();
            Assert.That(cut.Markup, Does.Contain("Only PlatformAdmin users can access"));
            Assert.That(cut.FindAll("table"), Is.Empty);
        }
    }

    [Test]
    public async Task AdminPlans_PlatformAdmin_CreatesOfferingDeletesUnusedAndComputesMrr()
    {
        var (ctx, catalog, store) = CreateContext(isPlatformAdmin: true);
        await store.UpsertAsync(new TenantEntitlementAssignment("acme-plant", DefaultPackageCatalog.GrowthSku, [DefaultPackageCatalog.AddOnErpClearanceSku]));

        using (ctx)
        {
            var cut = ctx.Render<AdminPlans>();
            Assert.That(cut.Markup, Does.Contain("Commercial Package Catalog"));
            Assert.That(cut.Markup, Does.Contain("$578")); // $499 Growth + $79 ERP AddOn

            var custom = new PackageDefinition(
                "custom-w2-pack",
                PackageKind.AddOn,
                "Wave 2 LATAM Pack",
                149m,
                new HashSet<EntitlementFeature> { EntitlementFeature.MultiCountryPacks },
                new QuotaLimits(0, 0, 0, 0));
            await catalog.UpsertAsync(custom);
            Assert.That(await catalog.GetBySkuAsync("custom-w2-pack"), Is.Not.Null);
            Assert.That(await catalog.DeleteAsync("custom-w2-pack"), Is.True);
            Assert.That((await store.GetAllAsync()).Count, Is.EqualTo(1));
        }
    }
}
