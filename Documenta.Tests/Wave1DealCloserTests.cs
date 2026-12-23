using System.IO.Compression;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Ai;
using Documenta.Web.Exports;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class Wave1DealCloserTests
{
    private const string TenantId = "wave1-plant";

    [Test]
    public async Task ManagedGeminiFallback_ActivatesOnGrowth_BlockedOnStarterWithoutAddon_AndRespectsAirGapLock()
    {
        var catalog = new InMemoryPackageCatalogStore();
        var assignments = new InMemoryTenantEntitlementStore();
        var entitlements = new EntitlementEvaluator(catalog, assignments, new InMemoryTenantUsageMeter());
        var opts = new AiPreVerificationOptions
        {
            Provider = "Local",
            PlatformManagedGeminiApiKey = "AIzaSy-platform-managed-test-key",
            PlatformManagedGeminiModel = "gemini-2.5-flash",
            LockToLocalOnly = false
        };
        var cfgSvc = new TenantAiConfigService(
            new InMemoryTenantAiConfigStore(),
            opts,
            new AiSecretProtector(Encoding.UTF8.GetBytes("wave1-test-protector-key-32bytes")),
            entitlements);

        // Growth -> Managed Gemini Flash active
        await assignments.UpsertAsync(new TenantEntitlementAssignment(TenantId, DefaultPackageCatalog.GrowthSku, []));
        var growthAi = await cfgSvc.ResolveEffectiveAsync(TenantId);
        Assert.That(growthAi.Provider, Is.EqualTo(AiProviderKind.Gemini));
        Assert.That(growthAi.Model, Is.EqualTo("gemini-2.5-flash"));
        Assert.That(growthAi.ApiKey, Is.EqualTo("AIzaSy-platform-managed-test-key"));

        // Starter -> ManagedOcr disabled -> stays Local (Tier-0)
        await assignments.UpsertAsync(new TenantEntitlementAssignment(TenantId, DefaultPackageCatalog.StarterSku, []));
        entitlements.InvalidateTenant(TenantId);
        var starterAi = await cfgSvc.ResolveEffectiveAsync(TenantId);
        Assert.That(starterAi.Provider, Is.EqualTo(AiProviderKind.Local));

        // Air-gap LockToLocalOnly -> never falls back to external Gemini even on Growth
        opts.LockToLocalOnly = true;
        await assignments.UpsertAsync(new TenantEntitlementAssignment(TenantId, DefaultPackageCatalog.GrowthSku, []));
        entitlements.InvalidateTenant(TenantId);
        var lockedAi = await cfgSvc.ResolveEffectiveAsync(TenantId);
        Assert.That(lockedAi.Provider, Is.EqualTo(AiProviderKind.Local));
    }

    [Test]
    public void ApErpExportBuilder_FormatsTangoAndSoftlandCsvs_AndNeutralizesFormulaInjection()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var org = new ContractorOrgView(
            Guid.NewGuid(), TenantId, "org-1", "=CMD|EvilSRL", "30-71122334-3", false,
            SubjectStatus.Active, ["plant-north"], null, null, 1, now);
        var hold = new PaymentClearanceDecision(
            TenantId, "org-1", "=CMD|EvilSRL", "2026-12", false, "HOLD",
            [], ["F.931 missing"], now);
        var cleared = new PaymentClearanceDecision(
            TenantId, "org-2", "Servicios Andinos S.A.", "2026-12", true, "CLEARED",
            [], [], now);

        var tango = ApErpExportBuilder.BuildCsv("tango", [(org, hold), (org with { ContractorOrgId = "org-2", Name = "Servicios Andinos S.A." }, cleared)]);
        Assert.That(tango, Does.StartWith("COD_PROVEE;RAZON_SOC;CUIT;PERIODO;ESTADO_PAGO;BLOQUEADO;MOTIVO_RETENCION;EVALUADO_UTC"));
        Assert.That(tango, Does.Contain("\"'=CMD|EvilSRL\""));
        Assert.That(tango, Does.Contain("\"HOLD\";\"S\""));
        Assert.That(tango, Does.Contain("\"CLEARED\";\"N\""));

        var softland = ApErpExportBuilder.BuildCsv("softland", [(org, hold)]);
        Assert.That(softland, Does.StartWith("CodAux,NomAux,RutAux,Periodo,EstadoPago,Retenido,Observaciones,FechaEvaluacionUtc"));
        Assert.That(softland, Does.Contain("\"HOLD\",\"1\""));

        Assert.Throws<DomainError>(() => ApErpExportBuilder.BuildCsv("unknown-erp", []));
    }

    [Test]
    public async Task LegalAuditPackZip_IncludesCoverSheetWaiversClearanceHistoryAndManifest()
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
            new HashSet<GatePassRole> { GatePassRole.HostAdmin });
        await new LatamCountryPackProvisioner(bus, readStore).ProvisionAsync(TenantId, "AR", admin);
        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, "org-ar", "Patagonia SRL", "30-71122334-3", false,
            ["plant-north"], null, null, admin));

        var waivers = new InMemoryEmergencyWaiverRequestStore();
        await waivers.CreateAsync(new EmergencyWaiverRequest(
            Guid.NewGuid(), TenantId, "org-ar", Guid.NewGuid(), RuleSubjectScope.Worker, "w-1", "Juan Perez",
            "AR-ART-NOREP", "ART No Repetición", "whatsapp:1", "WhatsApp", "5491112345678", "es", 72,
            "Blurry scan at 06:00 AM", ["blurry"], EmergencyWaiverRequestStatus.Approved,
            DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1), "alice", "Alice", "Approved 72h", DateTimeOffset.UtcNow.AddHours(70)));

        var exporter = new AuditExportService(
            readStore,
            eventStore,
            new InMemoryBlobStorage(new BlobStorageOptions()),
            new ClearanceEvaluator(readStore),
            new PaymentClearanceEvaluator(readStore),
            waivers);

        var zipBytes = await exporter.BuildLegalAuditPackZipAsync(TenantId, "2026-12");
        using var ms = new MemoryStream(zipBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);

        Assert.That(names, Does.Contain("LEGAL_DEFENSE_COVER.md"));
        Assert.That(names, Does.Contain("waiver-escalations.json"));
        Assert.That(names, Does.Contain("payment-clearance-history.json"));
        Assert.That(names, Does.Contain("manifest.sha256"));

        using var reader = new StreamReader(zip.GetEntry("LEGAL_DEFENSE_COVER.md")!.Open());
        var coverText = await reader.ReadToEndAsync();
        Assert.That(coverText, Does.Contain("Art. 30 LCT"));
        Assert.That(coverText, Does.Contain("1 HostAdmin-approved"));
        Assert.That(coverText, Does.Contain("VERIFIED (INTACT)"));
    }
}
