using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Ai;
using Documenta.Web.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class SecurityP1Tests
{
    private const string TenantId = "acme-mining";
    private const string OrgId = "andes-contractors";
    private const string HostCuit = "20-30123456-3";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin, GatePassRole.HostComplianceReviewer });

    [Test]
    public async Task ClamAvScanner_StreamsChunksAndReturnsTrueOnOk_AndFalseOnEicarFound()
    {
        using var server = new FakeClamdServer();
        var scanner = new ClamAvMalwareScanner(
            new ClamAvScannerOptions
            {
                Host = "127.0.0.1",
                Port = server.Port,
                TimeoutSeconds = 5,
                FailClosed = true,
                ChunkSizeBytes = 1024
            },
            NullLogger<ClamAvMalwareScanner>.Instance);

        Assert.That(await scanner.PingAsync(), Is.True);

        var cleanBytes = new byte[2500];
        Array.Fill(cleanBytes, (byte)'A');
        Assert.That(await scanner.IsCleanAsync(cleanBytes), Is.True);

        var eicarBytes = Encoding.ASCII.GetBytes("X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");
        Assert.That(await scanner.IsCleanAsync(eicarBytes), Is.False);
    }

    [Test]
    public async Task ClamAvScanner_EnforcesFailClosedWhenUnreachable_AndRespectsFailOpenOption()
    {
        // Bind and immediately release an ephemeral port so nothing is listening on it.
        int closedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }

        var failClosed = new ClamAvMalwareScanner(
            new ClamAvScannerOptions { Host = "127.0.0.1", Port = closedPort, TimeoutSeconds = 2, FailClosed = true },
            NullLogger<ClamAvMalwareScanner>.Instance);
        Assert.That(await failClosed.IsCleanAsync([1, 2, 3]), Is.False);

        var failOpen = new ClamAvMalwareScanner(
            new ClamAvScannerOptions { Host = "127.0.0.1", Port = closedPort, TimeoutSeconds = 2, FailClosed = false },
            NullLogger<ClamAvMalwareScanner>.Instance);
        Assert.That(await failOpen.IsCleanAsync([1, 2, 3]), Is.True);
    }

    [Test]
    public async Task SensitivePiiLinkOnly_BlocksEmoAndF931OnWhatsApp_WithoutPersistingBytes_AndAllowsNonSensitiveArt()
    {
        var h = await BuildWhatsAppHarnessAsync();
        await h.Privacy.UpsertAsync(new TenantPrivacyPolicy(
            TenantId,
            WhatsAppLinkOnlyForSensitivePii: true,
            BlockAllWhatsAppMedia: false,
            SensitiveRulePatterns: TenantPrivacyPolicy.DefaultSensitiveRulePatterns,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedByActorId: "alice"));

        var link = new WhatsAppContactLink("5491166554433", TenantId, OrgId, "es");
        await h.Contacts.LinkAsync(link.Phone, TenantId, OrgId, link.Locale);

        // 1. EMO medical exam filename -> rejected BEFORE media download!
        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("p1", link.Phone, "document", null, "med-emo", "application/pdf", "examen-EMO-juan.pdf"));
        Assert.That(h.Media.FetchCount, Is.EqualTo(0));
        Assert.That(h.Sender.Messages.Last(), Does.Contain("Ley 25.326"));
        Assert.That(h.Sender.Messages.Last(), Does.Contain("https://portal.test/contractor"));

        // 2. Unnamed PDF whose extracted text contains F.931 -> rejected BEFORE blob storage!
        var f931Bytes = Encoding.UTF8.GetBytes($"%PDF-1.4\nFormulario F.931 ARCA Periodo 03/2026 CUIT {HostCuit}");
        h.Media.Add("med-f931", MediaFetchResult.Ok(f931Bytes, "application/pdf"));
        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("p2", link.Phone, "document", null, "med-f931", "application/pdf", "scan_001.pdf"));
        Assert.That(h.Sender.Messages.Last(), Does.Contain("https://portal.test/contractor"));
        Assert.That(await h.Sessions.GetAsync(link.Phone), Is.Null);
        Assert.That(await h.ReadStore.GetCredentialsAsync(TenantId, OrgId), Is.Empty);

        // 3. Non-sensitive ART certificate is still accepted normally!
        var artBytes = Encoding.UTF8.GetBytes($"%PDF-1.4\nPoliza ART con Clausula de No Repeticion a favor de {HostCuit} 2028-12-31");
        h.Media.Add("med-art", MediaFetchResult.Ok(artBytes, "application/pdf"));
        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("p3", link.Phone, "document", null, "med-art", "application/pdf", "art-poliza.pdf"));
        Assert.That(await h.Sessions.GetAsync(link.Phone), Is.Not.Null);
    }

    [Test]
    public async Task BlockAllWhatsAppMedia_StrictAirGapMode_RejectsAllAttachmentsBeforeDownload()
    {
        var h = await BuildWhatsAppHarnessAsync();
        await h.Privacy.UpsertAsync(new TenantPrivacyPolicy(
            TenantId,
            WhatsAppLinkOnlyForSensitivePii: true,
            BlockAllWhatsAppMedia: true,
            SensitiveRulePatterns: TenantPrivacyPolicy.DefaultSensitiveRulePatterns,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedByActorId: "alice"));

        var link = new WhatsAppContactLink("56999887766", TenantId, OrgId, "en");
        await h.Contacts.LinkAsync(link.Phone, TenantId, OrgId, link.Locale);

        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("p4", link.Phone, "image", null, "med-any", "image/jpeg", "photo.jpg"));
        Assert.That(h.Media.FetchCount, Is.EqualTo(0));
        Assert.That(h.Sender.Messages.Last(), Does.Contain("Sensitive PII Link-Only"));
        Assert.That(h.Sender.Messages.Last(), Does.Contain("https://portal.test/contractor"));
    }

    private sealed class FakeClamdServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public int Port { get; }

        public FakeClamdServer()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    await using var stream = client.GetStream();
                    var cmd = await ReadNullTerminatedAsync(stream, _cts.Token).ConfigureAwait(false);
                    if (cmd == "zPING")
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("PONG\0"), _cts.Token).ConfigureAwait(false);
                        continue;
                    }

                    if (cmd == "zINSTREAM")
                    {
                        using var body = new MemoryStream();
                        var lenBuf = new byte[4];
                        while (true)
                        {
                            await stream.ReadExactlyAsync(lenBuf, _cts.Token).ConfigureAwait(false);
                            var len = BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
                            if (len == 0)
                            {
                                break;
                            }

                            var chunk = new byte[len];
                            await stream.ReadExactlyAsync(chunk, _cts.Token).ConfigureAwait(false);
                            body.Write(chunk, 0, chunk.Length);
                        }

                        var text = Encoding.ASCII.GetString(body.ToArray());
                        var reply = text.Contains("EICAR-STANDARD-ANTIVIRUS-TEST-FILE", StringComparison.Ordinal)
                            ? "stream: Eicar-Test-Signature FOUND\0"
                            : "stream: OK\0";
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), _cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
            }
        }

        private static async Task<string> ReadNullTerminatedAsync(NetworkStream stream, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            var b = new byte[1];
            while (await stream.ReadAsync(b, ct).ConfigureAwait(false) == 1)
            {
                if (b[0] == 0)
                {
                    break;
                }

                ms.WriteByte(b[0]);
            }

            return Encoding.ASCII.GetString(ms.ToArray());
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _loop.Wait(TimeSpan.FromSeconds(1)); } catch { /* shutting down */ }
            _cts.Dispose();
        }
    }

    private sealed class CapturingSender : IWhatsAppSender
    {
        public List<string> Messages { get; } = [];
        public Task SendTextAsync(string toPhone, string text, CancellationToken ct = default)
        {
            Messages.Add(text);
            return Task.CompletedTask;
        }
    }

    private sealed class CountingMediaSource : IWhatsAppMediaSource
    {
        private readonly Dictionary<string, MediaFetchResult> _items = [];
        public int FetchCount { get; private set; }
        public void Add(string id, MediaFetchResult res) => _items[id] = res;
        public Task<MediaFetchResult> FetchAsync(string mediaId, CancellationToken ct = default)
        {
            FetchCount++;
            return Task.FromResult(_items.TryGetValue(mediaId, out var r) ? r : MediaFetchResult.Reject("not-found"));
        }
    }

    private sealed record WhatsAppHarness(
        InMemoryGatePassReadStore ReadStore,
        InMemoryWhatsAppSessionStore Sessions,
        InMemoryTenantPrivacyPolicyStore Privacy,
        WhatsAppContactDirectory Contacts,
        WhatsAppIngestService Ingest,
        CapturingSender Sender,
        CountingMediaSource Media);

    private static async Task<WhatsAppHarness> BuildWhatsAppHarnessAsync()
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

        await new LatamCountryPackProvisioner(bus, readStore).ProvisionAsync(TenantId, "AR", HostAdmin);
        var now = DateTimeOffset.UtcNow;
        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, OrgId, "Andes Mining SRL", HostCuit, false, ["mine-1"],
            now.AddDays(-5), now.AddDays(300), HostAdmin));

        var blobs = new InMemoryBlobStorage(new BlobStorageOptions());
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Latam:HostTaxIds:{TenantId}"] = HostCuit,
            ["WhatsApp:PortalUrl"] = "https://portal.test/contractor"
        }).Build();
        var preVerifier = new CredentialPreVerificationCoordinator(
            readStore, blobs, new LocalHeuristicPreVerifier(), new InMemoryDocumentPreVerificationStore(), cfg);
        var sessions = new InMemoryWhatsAppSessionStore();
        var privacy = new InMemoryTenantPrivacyPolicyStore();
        var paymentEval = new PaymentClearanceEvaluator(readStore);
        var engine = new WhatsAppConversationEngine(sessions, readStore, blobs, paymentEval, bus, preVerifier, null, privacy, cfg);
        var contacts = new WhatsAppContactDirectory(new InMemoryWhatsAppContactStore());
        var sender = new CapturingSender();
        var media = new CountingMediaSource();
        var ingest = new WhatsAppIngestService(
            contacts, paymentEval, media, new NoOpMalwareScanner(),
            new InMemoryWhatsAppMessageDeduper(), new WhatsAppRateLimiter(100), sender, cfg, engine, privacy);

        return new WhatsAppHarness(readStore, sessions, privacy, contacts, ingest, sender, media);
    }
}
