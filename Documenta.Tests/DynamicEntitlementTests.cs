using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Ai;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class DynamicEntitlementTests
{
    private const string TenantId = "ent-tenant";

    [Test]
    public async Task StarterPlusAddOns_UnionsCapabilitiesAndQuotas_AndDynamicCatalogUpdateTakesEffectImmediately()
    {
        var catalog = new InMemoryPackageCatalogStore();
        var assignments = new InMemoryTenantEntitlementStore();
        var meter = new InMemoryTenantUsageMeter();
        var evaluator = new EntitlementEvaluator(catalog, assignments, meter);

        // 1. Starter alone: Tier-0 + BYOAI, 0 WhatsApp convs, no ERP clearance
        await assignments.UpsertAsync(new TenantEntitlementAssignment(
            TenantId,
            DefaultPackageCatalog.StarterSku,
            AddOnSkus: []));

        var starter = await evaluator.ResolveAsync(TenantId);
        Assert.That(starter.HasFeature(EntitlementFeature.CoreGatePassQr), Is.True);
        Assert.That(starter.HasFeature(EntitlementFeature.ByoaiCustomKey), Is.True);
        Assert.That(starter.HasFeature(EntitlementFeature.WhatsAppIntakeAndWaiver), Is.False);
        Assert.That(starter.HasFeature(EntitlementFeature.MonthlyComplianceAndErpClearance), Is.False);
        Assert.That(starter.Quotas.MaxActiveSubjects, Is.EqualTo(150));

        var ex = Assert.ThrowsAsync<DomainError>(async () =>
            await evaluator.EnsureFeatureAsync(TenantId, EntitlementFeature.MonthlyComplianceAndErpClearance));
        Assert.That(ex!.Name, Is.EqualTo("entitlement-feature-disabled"));

        // 2. Attach Managed OCR (+500) & WhatsApp (+500) add-ons -> additive quotas + unioned features
        await assignments.UpsertAsync(new TenantEntitlementAssignment(
            TenantId,
            DefaultPackageCatalog.StarterSku,
            AddOnSkus: [DefaultPackageCatalog.AddOnManagedOcr500Sku, DefaultPackageCatalog.AddOnWhatsApp500Sku]));
        evaluator.InvalidateTenant(TenantId);

        var withAddOns = await evaluator.ResolveAsync(TenantId);
        Assert.That(withAddOns.HasFeature(EntitlementFeature.ManagedOcr), Is.True);
        Assert.That(withAddOns.HasFeature(EntitlementFeature.WhatsAppIntakeAndWaiver), Is.True);
        Assert.That(withAddOns.Quotas.MaxMonthlyOcrDocs, Is.EqualTo(500));
        Assert.That(withAddOns.Quotas.MaxMonthlyWhatsAppConvs, Is.EqualTo(500));

        // 3. Dynamic catalog mutation (no redeploy): move SensitivePiiLinkOnly onto Starter
        var starterDef = await catalog.GetBySkuAsync(DefaultPackageCatalog.StarterSku);
        var updatedFeatures = new HashSet<EntitlementFeature>(starterDef!.Features) { EntitlementFeature.SensitivePiiLinkOnly };
        await catalog.UpsertAsync(starterDef with { Features = updatedFeatures, CatalogVersion = starterDef.CatalogVersion + 1 });
        evaluator.InvalidateAll();

        var afterCatalogMove = await evaluator.ResolveAsync(TenantId);
        Assert.That(afterCatalogMove.HasFeature(EntitlementFeature.SensitivePiiLinkOnly), Is.True);
        Assert.That(afterCatalogMove.CatalogVersion, Is.EqualTo(2));
    }

    [Test]
    public async Task ShadowPilot_Enforces25SubjectCap_200WhatsAppCap_And30DayHardExpiry()
    {
        var catalog = new InMemoryPackageCatalogStore();
        var assignments = new InMemoryTenantEntitlementStore();
        var meter = new InMemoryTenantUsageMeter();
        var evaluator = new EntitlementEvaluator(catalog, assignments, meter);

        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        await assignments.UpsertAsync(new TenantEntitlementAssignment(
            TenantId,
            DefaultPackageCatalog.ShadowPilotSku,
            AddOnSkus: [],
            PilotExpiresAtUtc: now.AddDays(30)));

        // Active subject cap (25)
        await evaluator.EnsureSubjectAndSiteQuotaAsync(TenantId, currentActiveSubjects: 24, nowUtc: now);
        var exSubj = Assert.ThrowsAsync<DomainError>(async () =>
            await evaluator.EnsureSubjectAndSiteQuotaAsync(TenantId, currentActiveSubjects: 25, nowUtc: now));
        Assert.That(exSubj!.Name, Is.EqualTo("entitlement-quota-exceeded"));

        // Monthly WhatsApp conv cap (200)
        for (var i = 0; i < 200; i++)
        {
            Assert.That(await evaluator.TryConsumeWhatsAppConvAsync(TenantId, now), Is.True);
        }

        Assert.That(await evaluator.TryConsumeWhatsAppConvAsync(TenantId, now), Is.False);

        // Day 31 hard expiry blocks mutating features
        var day31 = now.AddDays(30);
        var exExp = Assert.ThrowsAsync<DomainError>(async () =>
            await evaluator.EnsureFeatureAsync(TenantId, EntitlementFeature.MonthlyComplianceAndErpClearance, nowUtc: day31));
        Assert.That(exExp!.Name, Is.EqualTo("entitlement-pilot-expired"));
    }

    [Test]
    public async Task ManagedOcrCapOverflow_DegradesGracefullyToTierZero_WithoutFailingCredentialPreCheck()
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

        var admin = new TenantActorContext("alice", "Alice", TenantId, null, null, [TenantId],
            new HashSet<GatePassRole> { GatePassRole.HostAdmin, GatePassRole.ContractorAdmin });
        var blobs = new InMemoryBlobStorage(new BlobStorageOptions());
        var pdfBytes = Encoding.UTF8.GetBytes("%PDF-1.4\nPoliza ART con Clausula de No Repeticion CUIT 20-30123456-3");
        await using var ms = new MemoryStream(pdfBytes);
        var stored = await blobs.PutEvidenceAsync(TenantId, ms, "art.pdf", "application/pdf");

        var credId = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            credId, TenantId, "org-1", RuleSubjectScope.ContractorOrg, "org-1", "AR-ART-NOREP",
            stored.StorageKey, stored.Sha256Hex, stored.FileName, stored.ContentType,
            "POL-123", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(90), admin));

        var catalog = new InMemoryPackageCatalogStore();
        var assignments = new InMemoryTenantEntitlementStore();
        // Starter with ManagedOcr add-on capped at 0 docs (exhausted) and Byoai disabled
        await assignments.UpsertAsync(new TenantEntitlementAssignment(
            TenantId,
            DefaultPackageCatalog.StarterSku,
            AddOnSkus: [DefaultPackageCatalog.AddOnManagedOcr500Sku],
            DisabledFeatureOverrides: new HashSet<EntitlementFeature> { EntitlementFeature.ByoaiCustomKey },
            QuotaOverrides: new QuotaLimits(1, 150, MaxMonthlyOcrDocs: 0, MaxMonthlyWhatsAppConvs: 0)));

        var evaluator = new EntitlementEvaluator(catalog, assignments, new InMemoryTenantUsageMeter());
        var spyVerifier = new SpyVerifier();
        var coordinator = new CredentialPreVerificationCoordinator(
            readStore, blobs, spyVerifier, new InMemoryDocumentPreVerificationStore(),
            new ConfigurationBuilder().Build(), evaluator);

        var result = await coordinator.PreVerifyCredentialAsync(TenantId, credId);
        Assert.That(spyVerifier.Called, Is.False);
        Assert.That(result.OptimizationApplied, Is.EqualTo("entitlement-ocr-cap-tier0"));
    }

    private sealed class SpyVerifier : IDocumentPreVerifier
    {
        public bool Called { get; private set; }
        public Task<DocumentPreVerificationResult> AnalyzeAsync(DocumentPreVerificationRequest request, CancellationToken ct = default)
        {
            Called = true;
            return Task.FromResult(new DocumentPreVerificationResult(
                request.CredentialId, request.TenantId, "Spy", null, null, null, [], 0.9, [], "ok", DateTimeOffset.UtcNow));
        }
    }
}
