using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class WhatsAppConversationalSubmitTests
{
    private const string TenantId = "acme-plant";
    private const string OrgId = "apex-contractors";
    private const string HostCuit = "20-30123456-3";
    private const string AppSecret = "pr-b-whatsapp-secret";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin, GatePassRole.HostComplianceReviewer });

    [Test]
    public async Task HintPreSelection_ConfirmsF931PeriodAndSubmits_OrDropsToMenuOnOption2()
    {
        var h = await BuildHarnessAsync();
        var link = new WhatsAppContactLink("5491122334455", TenantId, OrgId, "es");
        var f931Bytes = Encoding.UTF8.GetBytes($"%PDF-1.4\nFormulario 931 ARCA. Periodo: 03/2026 CUIT {HostCuit}");

        var prompt = await h.Engine.StartFromMediaAsync(
            link,
            new InboundWhatsAppMessage("m1", link.Phone, "document", null, "med-1", "application/pdf", "f931.pdf"),
            MediaFetchResult.Ok(f931Bytes, "application/pdf"));
        Assert.That(prompt, Does.Contain("AR-AFIP-F931").Or.Contain("F.931"));
        Assert.That(prompt, Does.Contain("2026-03"));

        var session = await h.Sessions.GetAsync(link.Phone);
        Assert.That(session, Is.Not.Null);
        var done = await h.Engine.ContinueFromTextAsync(link, session!, "1");
        Assert.That(done, Does.Contain("Recibido:"));
        Assert.That(done, Does.Contain("2026-03"));
        Assert.That(done, Does.Contain("sin observaciones"));
        Assert.That(await h.Sessions.GetAsync(link.Phone), Is.Null);

        var creds = await h.ReadStore.GetCredentialsAsync(TenantId, OrgId);
        var submitted = creds.Single(c => c.RuleCode == "AR-AFIP-F931");
        Assert.That(submitted.BillingPeriod, Is.EqualTo("2026-03"));
        Assert.That(submitted.SubmittedByActorId, Does.StartWith("whatsapp:"));
        Assert.That(submitted.Status, Is.EqualTo(CredentialStatus.Submitted));

        // Second upload: reject hint ("2"), choose AR-ART-NOREP from menu, supply expiry -> flags missing No Repetición clause
        var p2 = await h.Engine.StartFromMediaAsync(
            link,
            new InboundWhatsAppMessage("m2", link.Phone, "document", null, "med-2", "application/pdf", "other.pdf"),
            MediaFetchResult.Ok(f931Bytes, "application/pdf"));
        Assert.That(p2, Does.Contain("1)"));

        var menu = await h.Engine.ContinueFromTextAsync(link, (await h.Sessions.GetAsync(link.Phone))!, "2");
        Assert.That(menu, Does.Contain("AR-ART-NOREP"));

        var s2 = (await h.Sessions.GetAsync(link.Phone))!;
        var norepIndex = s2.RuleOptions.Select((r, i) => (r, i)).First(x => x.r.RuleCode == "AR-ART-NOREP").i + 1;
        var askDate = await h.Engine.ContinueFromTextAsync(link, s2, norepIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.That(askDate, Does.Contain("vencimiento"));

        var doneWithMismatch = await h.Engine.ContinueFromTextAsync(link, (await h.Sessions.GetAsync(link.Phone))!, "31/12/2028");
        Assert.That(doneWithMismatch, Does.Contain("observación"));
        Assert.That(doneWithMismatch, Does.Contain("no-repetition-clause-missing"));
    }

    [Test]
    public async Task WorkerRuleSelection_MatchesTypedDocumentNumber_AndWorkerLockedPhoneAutoSelectsSingleRule()
    {
        var h = await BuildHarnessAsync();
        var adminLink = new WhatsAppContactLink("5491100001111", TenantId, OrgId, "en");
        var genericPdf = Encoding.UTF8.GetBytes("%PDF-1.4\nCertificate POL-HEIGHT-7788 valid 2028-11-30");

        var menu = await h.Engine.StartFromMediaAsync(
            adminLink,
            new InboundWhatsAppMessage("m10", adminLink.Phone, "document", null, "med-10", "application/pdf", "cert.pdf"),
            MediaFetchResult.Ok(genericPdf, "application/pdf"));
        Assert.That(menu, Does.Contain("Choose the rule"));

        var s1 = (await h.Sessions.GetAsync(adminLink.Phone))!;
        var workerRuleIdx = s1.RuleOptions.Select((r, i) => (r, i)).First(x => x.r.AppliesTo == RuleSubjectScope.Worker && x.r.RequiresExpiryDate).i + 1;
        var subjMenu = await h.Engine.ContinueFromTextAsync(adminLink, s1, workerRuleIdx.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.That(subjMenu, Does.Contain("Choose the worker"));
        Assert.That(subjMenu, Does.Contain("30.111.222"));

        // Pick worker by typed document number (without dots)
        var datePrompt = await h.Engine.ContinueFromTextAsync(adminLink, (await h.Sessions.GetAsync(adminLink.Phone))!, "30111222");
        Assert.That(datePrompt, Does.Contain("2028-11-30"));

        // Reply "1" to accept auto-detected expiry date
        var submittedMsg = await h.Engine.ContinueFromTextAsync(adminLink, (await h.Sessions.GetAsync(adminLink.Phone))!, "1");
        Assert.That(submittedMsg, Does.Contain("Received:"));
        Assert.That(submittedMsg, Does.Contain("2028-11-30"));

        // Worker-locked phone with a dedicated profile containing 1 pending worker rule -> auto-selects rule & worker!
        var soloProfileId = Guid.NewGuid();
        await h.Bus.SendAsync(new CreateComplianceProfileCommand(soloProfileId, TenantId, "worker-only-1", "Worker Only", "Desc", HostAdmin));
        await h.Bus.SendAsync(new AddComplianceRuleCommand(
            soloProfileId, TenantId, 0, "W-PPE-ONCE", "Entrega de EPI", RuleSubjectScope.Worker,
            requiresExpiryDate: false, warningDaysBeforeExpiry: 0, mandatory: true, actor: HostAdmin,
            periodicity: RulePeriodicity.OneTime));
        var lockedWorkerId = Guid.NewGuid();
        await h.Bus.SendAsync(new RegisterWorkerCommand(
            lockedWorkerId, TenantId, OrgId, "Ana Silva", "99.888.777", ["worker-only-1"], null, HostAdmin));

        var workerLink = new WhatsAppContactLink("5511999998888", TenantId, OrgId, "pt", Revoked: false, WorkerId: lockedWorkerId.ToString());
        var autoDone = await h.Engine.StartFromMediaAsync(
            workerLink,
            new InboundWhatsAppMessage("m11", workerLink.Phone, "image", null, "med-11", "image/png", "epi.png"),
            MediaFetchResult.Ok([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2], "image/png"));
        Assert.That(autoDone, Does.Contain("Recebido:"));
        Assert.That(autoDone, Does.Contain("Entrega de EPI"));

        var workerCreds = await h.ReadStore.GetCredentialsForSubjectAsync(TenantId, OrgId, RuleSubjectScope.Worker, lockedWorkerId.ToString());
        Assert.That(workerCreds, Has.Count.EqualTo(1));
        Assert.That(workerCreds[0].SubmittedByActorId, Does.Contain(":worker:"));
    }

    [Test]
    public async Task Session_SupportsCancelTimeoutAndSingleRepromptBeforeCancelling()
    {
        var h = await BuildHarnessAsync();
        var link = new WhatsAppContactLink("5491133334444", TenantId, OrgId, "es");
        var pdf = Encoding.UTF8.GetBytes("%PDF-1.4\nPlain doc");
        var t0 = DateTimeOffset.UtcNow;

        // 1. Invalid input once -> re-prompts; invalid input twice -> cancels
        await h.Engine.StartFromMediaAsync(
            link, new InboundWhatsAppMessage("c1", link.Phone, "document", null, "1"), MediaFetchResult.Ok(pdf, "application/pdf"), t0);
        var reprompt = await h.Engine.ContinueFromTextAsync(link, (await h.Sessions.GetAsync(link.Phone))!, "999", t0.AddMinutes(1));
        Assert.That(reprompt, Does.StartWith("Entrada inválida"));
        var cancelled = await h.Engine.ContinueFromTextAsync(link, (await h.Sessions.GetAsync(link.Phone))!, "bad", t0.AddMinutes(2));
        Assert.That(cancelled, Does.Contain("cancelada"));
        Assert.That(await h.Sessions.GetAsync(link.Phone), Is.Null);

        // 2. Explicit CANCELAR
        await h.Engine.StartFromMediaAsync(
            link, new InboundWhatsAppMessage("c2", link.Phone, "document", null, "2"), MediaFetchResult.Ok(pdf, "application/pdf"), t0);
        var userCancel = await h.Engine.ContinueFromTextAsync(link, (await h.Sessions.GetAsync(link.Phone))!, "CANCELAR", t0.AddMinutes(1));
        Assert.That(userCancel, Is.EqualTo("Carga cancelada."));
        Assert.That(await h.Sessions.GetAsync(link.Phone), Is.Null);

        // 3. 30-minute session timeout
        await h.Engine.StartFromMediaAsync(
            link, new InboundWhatsAppMessage("c3", link.Phone, "document", null, "3"), MediaFetchResult.Ok(pdf, "application/pdf"), t0);
        var expired = await h.Engine.ContinueFromTextAsync(link, (await h.Sessions.GetAsync(link.Phone))!, "1", t0.AddMinutes(31));
        Assert.That(expired, Does.Contain("Sesión expirada"));
        Assert.That(await h.Sessions.GetAsync(link.Phone), Is.Null);
    }

    [Test]
    public void SyntheticWhatsAppActors_EnforceLeastPrivilegeOrgAndScopeBoundaries()
    {
        var orgLink = new WhatsAppContactLink("5491144445555", TenantId, OrgId, "es");
        var orgActor = WhatsAppActorFactory.CreateActor(orgLink);
        Assert.That(orgActor.CanManageContractorOrg(TenantId, OrgId), Is.True);
        Assert.That(orgActor.CanManageContractorOrg(TenantId, "other-org"), Is.False);
        Assert.That(orgActor.CanReviewCompliance(TenantId), Is.False);
        Assert.That(orgActor.CanManageHostTenant(TenantId), Is.False);

        var workerLink = new WhatsAppContactLink("5491144446666", TenantId, OrgId, "es", WorkerId: "w-1");
        var workerActor = WhatsAppActorFactory.CreateActor(workerLink);
        Assert.That(workerActor.CanManageContractorOrg(TenantId, OrgId), Is.False);
        Assert.That(workerActor.HasRole(GatePassRole.ContractorWorker), Is.True);

        var hTask = BuildHarnessAsync();
        var h = hTask.GetAwaiter().GetResult();

        // Worker actor cannot submit ContractorOrg credential
        Assert.ThrowsAsync<DomainError>(async () =>
            await h.Bus.SendAsync(new SubmitCredentialCommand(
                Guid.NewGuid(), TenantId, OrgId, RuleSubjectScope.ContractorOrg, OrgId,
                "AR-ART-NOREP", "k", "h", "f.pdf", "application/pdf", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), workerActor)));

        // Org WhatsApp actor cannot approve credentials
        Assert.ThrowsAsync<DomainError>(async () =>
            await h.Bus.SendAsync(new ApproveCredentialCommand(Guid.NewGuid(), TenantId, 0, null, "nope", orgActor)));
    }

    [Test]
    public async Task EndToEndWebhookToRejection_SubmitsCredentialAndSendsProactiveRejectionTemplate()
    {
        var sender = new RecordingTemplateSender();
        var mediaBytes = Encoding.UTF8.GetBytes($"%PDF-1.4\nFormulario 931 ARCA. Periodo: 04/2026 CUIT {HostCuit}");
        var (app, client) = await StartWebHostAsync(sender, MediaFetchResult.Ok(mediaBytes, "application/pdf"));
        await using var _ = app;
        using var __ = client;

        var adminJwt = await LoginJwtAsync(client, "alice");

        // Provision AR pack so AR-AFIP-F931 exists in acme-plant
        using var prov = await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/country-packs/AR/provision", adminJwt));
        Assert.That(prov.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // Link phone for apex-contractors
        using var linkResp = await client.SendAsync(AuthReq(HttpMethod.Post,
            $"/api/v1/tenants/{TenantId}/contractors/{OrgId}/whatsapp-link", adminJwt,
            new { phone = "+54 9 11 7777 8888", locale = "es-AR" }));
        Assert.That(linkResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // 1. Inbound signed document webhook -> worker prompts hint confirmation
        await PostSignedWebhookAsync(client, new
        {
            from = "5491177778888",
            id = "wamid.e2e.1",
            type = "document",
            document = new { id = "media-f931", mime_type = "application/pdf", filename = "f931-abr.pdf" }
        });
        var msgs = await sender.WaitForTotalAsync(1);
        Assert.That(msgs[0], Does.Contain("2026-04"));

        // 2. Inbound signed "1" confirmation -> submits credential & runs pre-check
        await PostSignedWebhookAsync(client, new
        {
            from = "5491177778888",
            id = "wamid.e2e.2",
            type = "text",
            text = new { body = "1" }
        });
        msgs = await sender.WaitForTotalAsync(2);
        Assert.That(msgs[1], Does.Contain("Recibido:"));

        // Verify credential exists in read store
        var readStore = app.Services.GetRequiredService<IGatePassReadStore>();
        var creds = await readStore.GetCredentialsAsync(TenantId, OrgId);
        var cred = creds.Single(c => c.RuleCode == "AR-AFIP-F931" && c.BillingPeriod == "2026-04");

        // 3. Host reviewer rejects credential via REST API -> triggers proactive WhatsApp template message!
        using var rej = await client.SendAsync(AuthReq(HttpMethod.Post,
            $"/api/v1/tenants/{TenantId}/credentials/{cred.Id}/reject", adminJwt,
            new { expectedVersion = cred.Version, reason = "Falta acuse de pago bancario" }));
        Assert.That(rej.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        msgs = await sender.WaitForTotalAsync(3);
        Assert.That(msgs[2], Does.Contain("TEMPLATE:gatepass_rejected_v1:es"));
        Assert.That(msgs[2], Does.Contain("Falta acuse de pago bancario"));
    }

    [Test]
    public async Task CloudApiSenderAndPromptHelpers_FormatTemplatesAndCoverEdgeBranches()
    {
        string? capturedBody = null;
        using var http = new HttpClient(new StubHttpHandler(async req =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var cloud = new CloudApiWhatsAppSender(http, "12345", "secret-token");
        await cloud.SendTemplateAsync("54911", "gatepass_rejected_v1", "es", ["Title", "Reason"]);
        Assert.That(capturedBody, Does.Contain("\"type\":\"template\""));
        Assert.That(capturedBody, Does.Contain("\"gatepass_rejected_v1\""));

        await new LoggingWhatsAppSender(NullLogger<LoggingWhatsAppSender>.Instance)
            .SendTemplateAsync("54911", "tpl", "es", ["a"]);

        Assert.That(WhatsAppPrompts.TryParseBillingPeriod("05/2026", out var p) && p == "2026-05", Is.True);
        Assert.That(WhatsAppPrompts.TryParseBillingPeriod("bad", out _), Is.False);
        foreach (var loc in new[] { "es", "pt", "en" })
        {
            Assert.That(WhatsAppPrompts.NoRulesText(loc), Is.Not.Empty);
            Assert.That(WhatsAppPrompts.NoSubjectsText(loc, RuleSubjectScope.Equipment), Is.Not.Empty);
            Assert.That(WhatsAppPrompts.NoSubjectsText(loc, RuleSubjectScope.Worker), Is.Not.Empty);
            Assert.That(WhatsAppPrompts.ExpiredSessionText(loc), Is.Not.Empty);
            Assert.That(WhatsAppPrompts.InvalidCancelledText(loc), Is.Not.Empty);
        }
    }

    private sealed record Harness(
        InMemoryBus Bus,
        InMemoryGatePassReadStore ReadStore,
        InMemoryWhatsAppSessionStore Sessions,
        WhatsAppConversationEngine Engine);

    private static async Task<Harness> BuildHarnessAsync()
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

        var provisioner = new LatamCountryPackProvisioner(bus, readStore);
        await provisioner.ProvisionAsync(TenantId, "AR", HostAdmin);

        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, OrgId, "Apex Contractors S.A.", HostCuit, false, ["site-a"], null, null, HostAdmin));
        await bus.SendAsync(new RegisterWorkerCommand(
            Guid.NewGuid(), TenantId, OrgId, "Juan Perez", "30.111.222", ["ar-base-entry", "ar-height-work"], null, HostAdmin));

        var blobs = new InMemoryBlobStorage(new BlobStorageOptions());
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"Latam:HostTaxIds:{TenantId}"] = HostCuit })
            .Build();
        var preVerifier = new CredentialPreVerificationCoordinator(
            readStore, blobs, new LocalHeuristicPreVerifier(), new InMemoryDocumentPreVerificationStore(), cfg);
        var sessions = new InMemoryWhatsAppSessionStore();
        var engine = new WhatsAppConversationEngine(
            sessions, readStore, blobs, new PaymentClearanceEvaluator(readStore), bus, preVerifier);

        return new Harness(bus, readStore, sessions, engine);
    }

    private sealed class StubMedia(MediaFetchResult result) : IWhatsAppMediaSource
    {
        public Task<MediaFetchResult> FetchAsync(string mediaId, CancellationToken ct = default) => Task.FromResult(result);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => fn(request);
    }

    private sealed class RecordingTemplateSender : IWhatsAppSender
    {
        private readonly List<string> _items = [];

        public Task SendTextAsync(string toPhone, string text, CancellationToken ct = default)
        {
            lock (_items)
            {
                _items.Add(text);
            }
            return Task.CompletedTask;
        }

        public Task SendTemplateAsync(string toPhone, string templateName, string languageCode, IReadOnlyList<string> bodyParameters, CancellationToken ct = default)
        {
            lock (_items)
            {
                _items.Add($"TEMPLATE:{templateName}:{languageCode}:{string.Join("|", bodyParameters)}");
            }
            return Task.CompletedTask;
        }

        public async Task<List<string>> WaitForTotalAsync(int expected)
        {
            for (var i = 0; i < 100; i++)
            {
                lock (_items)
                {
                    if (_items.Count >= expected)
                    {
                        return [.. _items];
                    }
                }
                await Task.Delay(40);
            }

            lock (_items)
            {
                return [.. _items];
            }
        }
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartWebHostAsync(
        IWhatsAppSender sender,
        MediaFetchResult media)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MongoDb"] = "",
            ["BlobStorage:ServiceUrl"] = "",
            ["Auth:Jwt:SigningKey"] = "whatsapp-pr-b-integration-test-jwt-signing-key-32b!",
            ["ExpiryAlerts:Enabled"] = "false",
            ["WhatsApp:AppSecret"] = AppSecret,
            ["WhatsApp:VerifyToken"] = "verify-prb",
            ["WhatsApp:Templates:CredentialRejected"] = "gatepass_rejected_v1",
            [$"Latam:HostTaxIds:{TenantId}"] = HostCuit
        });

        var (bus, _, blobOptions, usesMongo) = builder.AddDocumentaServices();
        builder.Services.AddSingleton(sender);
        builder.Services.AddSingleton<IWhatsAppMediaSource>(new StubMedia(media));
        var app = builder.Build();

        app.Services.GetRequiredService<DocumentCommandHandlers>().RegisterOn(bus);
        app.Services.GetRequiredService<GatePassReadModelProjector>().RegisterOn(bus);
        app.Services.GetRequiredService<GatePassCommandHandlers>().RegisterOn(bus);
        app.Services.GetRequiredService<GateCheckCommandHandlers>().RegisterOn(bus);

        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthAndDocumentApiEndpoints(usesMongo, blobOptions);

        var apiV1 = app.MapGroup("/api/v1");
        apiV1.MapApiV1AuthAndEvidence(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapGatePassApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapLatamApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapLatamL2ApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        app.MapWhatsAppWebhook();

        await app.StartAsync();
        await app.Services.GetRequiredService<GatePassSampleSeeder>().SeedAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) });
    }

    private static async Task PostSignedWebhookAsync(HttpClient client, object messageObj)
    {
        var json = JsonSerializer.Serialize(new
        {
            entry = new[] { new { changes = new[] { new { value = new { messages = new[] { messageObj } } } } } }
        });
        var bytes = Encoding.UTF8.GetBytes(json);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/webhooks/whatsapp")
        {
            Content = new ByteArrayContent(bytes)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var sig = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(AppSecret), bytes));
        req.Headers.Add("X-Hub-Signature-256", "sha256=" + sig);
        using var resp = await client.SendAsync(req);
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private static async Task<string> LoginJwtAsync(HttpClient client, string username)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/token", new TokenLoginRequest(username, "documenta"));
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("accessToken").GetString()!;
    }

    private static HttpRequestMessage AuthReq(HttpMethod method, string path, string jwt, object? body = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }

        return req;
    }
}
