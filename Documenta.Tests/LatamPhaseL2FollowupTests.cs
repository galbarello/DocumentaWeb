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
public class LatamPhaseL2FollowupTests
{
    private const string TenantId = "acme-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    [Test]
    public async Task Coordinator_AppendsStatutoryFindingsForArRules_AndStaysCleanWhenValid()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var gpStore = new InMemoryGatePassReadStore();
        new GatePassReadModelProjector(gpStore).RegisterOn(bus);
        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore)).RegisterOn(bus);

        var blobs = new InMemoryBlobStorage(new BlobStorageOptions());
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"Latam:HostTaxIds:{TenantId}"] = "20-30123456-3" })
            .Build();
        var store = new InMemoryDocumentPreVerificationStore();
        var coordinator = new CredentialPreVerificationCoordinator(gpStore, blobs, new LocalHeuristicPreVerifier(), store, cfg);

        async Task<Guid> SubmitAsync(string body, string rule)
        {
            await using var ms = new MemoryStream(Encoding.UTF8.GetBytes("%PDF-1.4\n" + body));
            var stored = await blobs.PutEvidenceAsync(TenantId, ms, "doc.pdf", "application/pdf");
            var id = Guid.NewGuid();
            await bus.SendAsync(new SubmitCredentialCommand(
                id, TenantId, "apex-contractors", RuleSubjectScope.ContractorOrg, "apex-contractors",
                rule, stored.StorageKey, stored.Sha256Hex, stored.FileName, stored.ContentType,
                null, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(300), HostAdmin));
            return id;
        }

        var bad = await coordinator.PreVerifyCredentialAsync(
            TenantId, await SubmitAsync("Certificado ART vigente CUIT 30-71234567-1", "AR-ART-NOREP"));
        Assert.That(bad.Mismatches, Has.Some.StartWith("no-repetition-clause-missing"));
        Assert.That(bad.Mismatches, Has.Some.StartWith("host-tax-id-not-found"));
        Assert.That(bad.Summary, Does.Contain("Statutory check flagged"));

        var good = await coordinator.PreVerifyCredentialAsync(
            TenantId, await SubmitAsync("Cláusula de No Repetición a favor de Acme CUIT 20-30123456-3 vigente", "AR-ART-NOREP"));
        Assert.That(good.Mismatches, Has.None.StartWith("no-repetition"));
        Assert.That(good.Mismatches, Has.None.StartWith("host-tax-id"));

        var other = await coordinator.PreVerifyCredentialAsync(
            TenantId, await SubmitAsync("Generic insurance certificate", "GENERIC-RULE"));
        Assert.That(other.Summary, Does.Not.Contain("Statutory check"));
    }

    [Test]
    public async Task ContactDirectory_PersistsLinksThroughStore()
    {
        var dir = new WhatsAppContactDirectory(new InMemoryWhatsAppContactStore());
        Assert.That(await dir.FindAsync("+54 9 11 5555 0000"), Is.Null);
        await dir.LinkAsync("+54 9 11 5555 0000", TenantId, "apex-contractors", "pt-BR");
        var found = await dir.FindAsync("5491155550000");
        Assert.That(found, Is.Not.Null);
        Assert.That(found!.Locale, Is.EqualTo("pt"));
        Assert.That(found.ContractorOrgId, Is.EqualTo("apex-contractors"));
    }
}
