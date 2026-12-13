using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Auth;
using Documenta.Web.Exports;
using Documenta.Web.Localization;
using Documenta.Web.Notifications;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class CommercialReadinessTests
{
    private const string TenantId = "acme-plant";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext Reviewer = new(
        "bob", "Bob Martinez", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext ContractorApex = new(
        "contractor1", "Elena Rojas", null, "apex-contractors", null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    private static readonly TenantActorContext GateGuard = new(
        "gate1", "Diego Morales", TenantId, null, "plant-north", [TenantId],
        new HashSet<GatePassRole> { GatePassRole.GateController });

    [Test]
    public async Task HmacWebhook_DeliversSignedPayloadWithRetryAndVerifiesSignature()
    {
        // Validate SSRF / URL policy
        Assert.Throws<DomainError>(() => CompositeNotificationDispatcher.ValidateTargetUrl("file:///etc/passwd", allowLoopback: true));
        Assert.Throws<DomainError>(() => CompositeNotificationDispatcher.ValidateTargetUrl("http://127.0.0.1:9999/hook", allowLoopback: false));

        var attempts = 0;
        string? receivedBody = null;
        string? receivedSig = null;
        string? receivedEvent = null;

        var receiverBuilder = WebApplication.CreateBuilder();
        receiverBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var receiver = receiverBuilder.Build();
        receiver.MapPost("/hook", async (HttpContext ctx) =>
        {
            attempts++;
            using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            receivedBody = await reader.ReadToEndAsync();
            receivedSig = ctx.Request.Headers[WebhookSignatureHelper.SignatureHeader].FirstOrDefault();
            receivedEvent = ctx.Request.Headers[WebhookSignatureHelper.EventHeader].FirstOrDefault();
            return attempts == 1 ? Results.StatusCode(500) : Results.Ok(new { Received = true });
        });
        await receiver.StartAsync();

        var hookUrl = $"{receiver.Urls.First()}/hook";
        const string secret = "super-secret-webhook-signing-key-2026";

        var webhookStore = new InMemoryWebhookStore();
        await webhookStore.AddSubscriptionAsync(new WebhookSubscription(
            Guid.NewGuid(), TenantId, "Test Receiver", hookUrl, secret,
            [NotificationEventType.GateAccessDenied], IsActive: true, DateTimeOffset.UtcNow));

        var services = new ServiceCollection();
        services.AddHttpClient("DocumentaWebhooks");
        await using var sp = services.BuildServiceProvider();

        var dispatcher = new CompositeNotificationDispatcher(
            webhookStore,
            sp.GetRequiredService<IHttpClientFactory>(),
            new NotificationOptions { AllowLoopbackWebhooks = true, MaxRetries = 3, WebhookTimeoutSeconds = 5 },
            NullLogger<CompositeNotificationDispatcher>.Instance);

        await dispatcher.DispatchAsync(new NotificationPayload(
            Guid.NewGuid(), TenantId, NotificationEventType.GateAccessDenied,
            "Gate Access Denied", "Worker Juan Perez denied at main-gate",
            "w1", "apex-contractors", null, DateTimeOffset.UtcNow));

        Assert.That(attempts, Is.EqualTo(2));
        Assert.That(receivedBody, Is.Not.Null);
        Assert.That(receivedEvent, Is.EqualTo(nameof(NotificationEventType.GateAccessDenied)));
        Assert.That(WebhookSignatureHelper.VerifySignatureHeader(secret, receivedBody!, receivedSig!), Is.True);
        Assert.That(WebhookSignatureHelper.VerifySignatureHeader(secret, receivedBody! + " ", receivedSig!), Is.False);

        var deliveries = await webhookStore.GetDeliveriesAsync(TenantId);
        Assert.That(deliveries, Has.Count.EqualTo(1));
        Assert.That(deliveries[0].Success, Is.True);
        Assert.That(deliveries[0].AttemptCount, Is.EqualTo(2));
        Assert.That(deliveries[0].StatusCode, Is.EqualTo(200));
    }

    [Test]
    public async Task AuditExportService_BuildsVerifiableSignedZipWithEvidenceAndFormulaSafeCsv()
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
        new GateCheckCommandHandlers(new Repository<GateCheckAggregate>(eventStore)).RegisterOn(bus);

        var blobStore = new InMemoryBlobStorage(new BlobStorageOptions());
        var clearance = new ClearanceEvaluator(readStore);
        var keyStore = new InMemoryTenantSigningKeyStore();
        var tokenService = new GateQrTokenService(keyStore, readStore, clearance);
        var gateService = new GateCheckService(bus, readStore, clearance, tokenService, eventStore);

        await new GatePassSampleSeeder(bus, readStore).SeedAsync();

        var worker = (await readStore.GetWorkersAsync(TenantId, "apex-contractors")).First(w => w.FullName.Contains("Juan"));
        var pdfBytes = Encoding.UTF8.GetBytes("%PDF-1.4\nSigned Audit Evidence\n%%EOF");
        await using var pdfStream = new MemoryStream(pdfBytes);
        var storedBlob = await blobStore.PutEvidenceAsync(TenantId, pdfStream, "evidence.pdf", "application/pdf");

        var credId = Guid.NewGuid();
        await bus.SendAsync(new SubmitCredentialCommand(
            credId, TenantId, "apex-contractors", RuleSubjectScope.Worker, worker.Id.ToString(),
            "WORK-AT-HEIGHT-INS", storedBlob.StorageKey, storedBlob.Sha256Hex, storedBlob.FileName,
            storedBlob.ContentType, "POL-AUDIT-1", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90), ContractorApex));
        await bus.SendAsync(new ApproveCredentialCommand(credId, TenantId, 0, DateTimeOffset.UtcNow.AddDays(90), "Verified", Reviewer));

        var qr = await tokenService.IssueWorkerQrTokenAsync(TenantId, worker.Id, "plant-north");
        await gateService.ScanAsync(TenantId, new GateScanRequest(qr.Token, "plant-north", "main-gate", GateDirection.Entry), GateGuard);

        var exportService = new AuditExportService(readStore, eventStore, blobStore, clearance);
        var zipBytes = await exportService.BuildAuditBundleZipAsync(TenantId, "apex-contractors");

        using var ms = new MemoryStream(zipBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        var manifestEntry = zip.GetEntry("manifest.sha256");
        Assert.That(manifestEntry, Is.Not.Null);
        using var manifestReader = new StreamReader(manifestEntry!.Open(), Encoding.UTF8);
        var manifestLines = (await manifestReader.ReadToEndAsync())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.That(manifestLines.Length, Is.GreaterThanOrEqualTo(5)); // 4 JSONs + at least 1 evidence PDF
        Assert.That(manifestLines.Any(l => l.Contains("evidence/", StringComparison.Ordinal) && l.EndsWith("evidence.pdf", StringComparison.Ordinal)), Is.True);

        // Cryptographically verify every single file in the zip matches manifest.sha256!
        foreach (var line in manifestLines)
        {
            var parts = line.Split("  ", 2, StringSplitOptions.None);
            var expectedSha = parts[0];
            var entryPath = parts[1];
            var entry = zip.GetEntry(entryPath);
            Assert.That(entry, Is.Not.Null, $"Missing entry {entryPath}");
            using var entryMs = new MemoryStream();
            await entry!.Open().CopyToAsync(entryMs);
            var actualSha = Convert.ToHexStringLower(SHA256.HashData(entryMs.ToArray()));
            Assert.That(actualSha, Is.EqualTo(expectedSha), $"SHA-256 mismatch for {entryPath}");
        }

        // Verify CSV formula-injection neutralization and CSV report outputs
        Assert.That(AuditExportService.EscapeCsvField("=cmd|' /C calc'!A0"), Is.EqualTo("'=cmd|' /C calc'!A0"));
        Assert.That(AuditExportService.EscapeCsvField("+SUM(A1:A2)"), Is.EqualTo("'+SUM(A1:A2)"));
        Assert.That(AuditExportService.EscapeCsvField("normal,value"), Is.EqualTo("\"normal,value\""));

        var logsCsv = await exportService.BuildGateLogsCsvAsync(TenantId);
        var musterCsv = await exportService.BuildMusterCsvAsync(TenantId);
        var matrixCsv = await exportService.BuildComplianceMatrixCsvAsync(TenantId);

        Assert.That(logsCsv, Does.Contain("Juan Perez"));
        Assert.That(musterCsv, Does.Contain("plant-north"));
        Assert.That(matrixCsv, Does.Contain("Automated Ladder #L-42"));
    }

    [Test]
    public void UiLocalizer_TogglesBetweenEnglishAndSpanishAndNotifiesSubscribers()
    {
        var loc = new UiLocalizer();
        var notifications = 0;
        loc.Changed += () => notifications++;

        Assert.That(loc.Language, Is.EqualTo("en"));
        Assert.That(loc.T("nav.hub"), Is.EqualTo("GatePass Hub"));
        Assert.That(loc.T("gate.granted"), Is.EqualTo("ACCESS GRANTED"));

        loc.ToggleLanguage();
        Assert.That(loc.Language, Is.EqualTo("es"));
        Assert.That(loc.T("nav.hub"), Is.EqualTo("Panel GatePass"));
        Assert.That(loc.T("gate.granted"), Is.EqualTo("ACCESO AUTORIZADO"));
        Assert.That(loc.T("unknown.key"), Is.EqualTo("unknown.key"));
        Assert.That(notifications, Is.EqualTo(1));
    }

    [Test]
    [Explicit("Requires a running MongoDB instance at mongodb://localhost:27017")]
    [Category("Integration")]
    public async Task MongoTenantDirectory_And_MongoWebhookStore_PersistInMongo()
    {
        var connectionString = Environment.GetEnvironmentVariable("DOCUMENTA_MONGODB_URI") ?? "mongodb://localhost:27017";
        var dbName = $"documenta_p6_it_{Guid.NewGuid():N}";
        var client = new MongoClient(connectionString);
        var db = client.GetDatabase(dbName);

        try
        {
            var dir = new MongoTenantDirectory(db);
            await dir.EnsureIndexesAsync();
            await dir.SeedFromOptionsIfEmptyAsync(new AuthOptions());

            var seeded = await dir.GetUsersForTenantAsync(TenantId);
            Assert.That(seeded.Count, Is.GreaterThanOrEqualTo(5));

            var invites = new InvitationService(dir);
            var created = await invites.CreateAsync(
                TenantId, "mongo@apex.com", "Mongo User", [GatePassRole.ContractorAdmin], "apex-contractors", null, 24, HostAdmin);
            var redeemed = await invites.RedeemAsync(created.RawToken, "mongo.apex", "Mongo User", "StrongPass2026!");
            Assert.That(redeemed.Username, Is.EqualTo("mongo.apex"));

            var deactivated = await dir.SetUserActiveAsync(TenantId, "mongo.apex", false);
            Assert.That(deactivated!.IsActive, Is.False);

            var webhookStore = new MongoWebhookStore(db);
            await webhookStore.EnsureIndexesAsync();
            var subId = Guid.NewGuid();
            await webhookStore.AddSubscriptionAsync(new WebhookSubscription(
                subId, TenantId, "Slack Hook", "https://hooks.example.com/test", "secret-1234567890",
                [NotificationEventType.ExpiryAlertTriggered], true, DateTimeOffset.UtcNow));

            await webhookStore.RecordDeliveryAsync(new WebhookDeliveryRecord(
                Guid.NewGuid(), TenantId, subId, NotificationEventType.ExpiryAlertTriggered,
                "https://hooks.example.com/test", 200, true, 1, null, DateTimeOffset.UtcNow));

            Assert.That(await webhookStore.GetSubscriptionsAsync(TenantId), Has.Count.EqualTo(1));
            Assert.That(await webhookStore.GetDeliveriesAsync(TenantId), Has.Count.EqualTo(1));
            Assert.That(await webhookStore.DeleteSubscriptionAsync(TenantId, subId), Is.True);
        }
        finally
        {
            await client.DropDatabaseAsync(dbName);
        }
    }
}
