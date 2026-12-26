using Documenta.Domain.GatePass;
using Documenta.Web.Ai;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class OpenRouterManagedOcrTests
{
    private static readonly AiSecretProtector Protector = new(new byte[32]);
    [Test]
    public async Task TenantAiConfigService_UsesOpenRouterManagedFallback_WhenGeminiKeyAbsentAndGrowthEnabled()
    {
        var catalog = new InMemoryPackageCatalogStore();
        var entStore = new InMemoryTenantEntitlementStore();
        var meter = new InMemoryTenantUsageMeter();
        var evaluator = new EntitlementEvaluator(catalog, entStore, meter);
        await entStore.UpsertAsync(new TenantEntitlementAssignment("t-or", DefaultPackageCatalog.GrowthSku, []));

        var opts = new AiPreVerificationOptions
        {
            Provider = "Local",
            PlatformManagedApiKey = "sk-or-v1-test-key",
            PlatformManagedEndpoint = "https://openrouter.ai/api/v1",
            PlatformManagedModel = "google/gemini-2.5-flash"
        };

        var svc = new TenantAiConfigService(new InMemoryTenantAiConfigStore(), opts, Protector, evaluator);
        var eff = await svc.ResolveEffectiveAsync("t-or");

        Assert.That(eff.Provider, Is.EqualTo(AiProviderKind.OpenAiCompatible));
        Assert.That(eff.Endpoint, Is.EqualTo("https://openrouter.ai/api/v1"));
        Assert.That(eff.Model, Is.EqualTo("google/gemini-2.5-flash"));
        Assert.That(eff.ApiKey, Is.EqualTo("sk-or-v1-test-key"));
    }

    [Test]
    public async Task TenantAiConfigService_StaysLocal_WhenStarterPlanLacksManagedOcr()
    {
        var catalog = new InMemoryPackageCatalogStore();
        var entStore = new InMemoryTenantEntitlementStore();
        var meter = new InMemoryTenantUsageMeter();
        var evaluator = new EntitlementEvaluator(catalog, entStore, meter);
        await entStore.UpsertAsync(new TenantEntitlementAssignment("t-starter", DefaultPackageCatalog.StarterSku, []));

        var opts = new AiPreVerificationOptions
        {
            Provider = "Local",
            PlatformManagedApiKey = "sk-or-v1-test-key"
        };

        var svc = new TenantAiConfigService(new InMemoryTenantAiConfigStore(), opts, Protector, evaluator);
        var eff = await svc.ResolveEffectiveAsync("t-starter");

        Assert.That(eff.Provider, Is.EqualTo(AiProviderKind.Local));
        Assert.That(eff.ApiKey, Is.Null);
    }
}
