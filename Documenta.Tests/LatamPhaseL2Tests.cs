using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Web;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class LatamPhaseL2Tests
{
    private const string Secret = "l2-whatsapp-app-secret";
    private const string HostCuit = "20-30123456-3";

    [Test]
    public void ClauseAnalyzer_ArgentinaNoRepeticion_MatchesHostCuitAndFlagsMissingOrWrongHost()
    {
        const string text = "CLÁUSULA DE NO REPETICIÓN. La aseguradora renuncia al derecho de repetición contra Acme S.A. CUIT 20-30123456-3.";
        var ok = StatutoryClauseAnalyzer.Analyze("AR", text, HostCuit, ruleCode: "AR-ART-NOREP");
        Assert.That(ok.IsClean, Is.True, string.Join("|", ok.Findings));
        Assert.That(ok.NoRepetitionClause && ok.HostTaxIdMatched, Is.True);
        Assert.That(ok.DocumentType, Is.EqualTo("NO-REPETICION"));

        var wrongHost = StatutoryClauseAnalyzer.Analyze("AR", text, "30-71234567-1", ruleCode: "AR-ART-NOREP");
        Assert.That(wrongHost.Findings, Has.Some.StartWith("host-tax-id-not-found"));

        var missing = StatutoryClauseAnalyzer.Analyze("AR", "Certificado de cobertura ART vigente", HostCuit, ruleCode: "AR-ART-NOREP");
        Assert.That(missing.Findings, Has.Some.StartWith("no-repetition-clause-missing"));
    }

    [Test]
    public void ClauseAnalyzer_ExtractsBillingPeriodForF931AndChileF30()
    {
        var f931 = StatutoryClauseAnalyzer.Analyze("AR", "Formulario 931 ARCA. Período: 03/2026 CUIT 20-30123456-3", HostCuit, "2026-03");
        Assert.That(f931.DocumentType, Is.EqualTo("F931"));
        Assert.That(f931.BillingPeriod, Is.EqualTo("2026-03"));
        Assert.That(f931.IsClean, Is.True, string.Join("|", f931.Findings));

        var mismatch = StatutoryClauseAnalyzer.Analyze("AR", "F.931 Periodo: 202602", HostCuit, "2026-03");
        Assert.That(mismatch.Findings, Has.Some.StartWith("billing-period-mismatch"));

        var cl = StatutoryClauseAnalyzer.Analyze(
            "CL", "Certificado F30-1 Dirección del Trabajo. Mes de Marzo 2026. RUT 11.111.111-1 sin multas previsionales", "11.111.111-1", "2026-03", "CL-DT-F30-1");
        Assert.That(cl.DocumentType, Is.EqualTo("F30-1"));
        Assert.That(cl.NoFinesStatement, Is.True);
        Assert.That(cl.IsClean, Is.True, string.Join("|", cl.Findings));

        var noPeriod = StatutoryClauseAnalyzer.Analyze("CL", "F30 sin fecha", null, "2026-03");
        Assert.That(noPeriod.Findings, Has.Some.StartWith("billing-period-not-found"));
    }

    [Test]
    public async Task RegistryService_OfflineChecksumAndHttpAdapterFallback()
    {
        var svc = new GovernmentRegistryService([new OfflineRegistryValidator("AR"), new OfflineRegistryValidator("CL")]);
        var good = await svc.LookupAsync("AR", HostCuit);
        Assert.That(good.Found, Is.True);
        Assert.That(good.Registry, Is.EqualTo("ARCA/AFIP"));
        Assert.That((await svc.LookupAsync("CL", "12.345.678-9")).Found, Is.False);
        Assert.That((await svc.LookupAsync("BR", "x")).Found, Is.False);

        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"found\":true,\"status\":\"ACTIVE\",\"legalName\":\"ACME SA\"}")
        }));
        var ok = await new HttpRegistryValidator("AR", "https://registry.test/v1", "k", http).LookupTaxStatusAsync(HostCuit);
        Assert.That(ok.Source, Is.EqualTo("registry-http"));
        Assert.That(ok.LegalName, Is.EqualTo("ACME SA"));

        using var failing = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)));
        var fb = await new HttpRegistryValidator("AR", "https://registry.test/v1", null, failing).LookupTaxStatusAsync(HostCuit);
        Assert.That(fb.Source, Is.EqualTo("offline-checksum"));
        Assert.That(fb.Detail, Does.StartWith("registry-unavailable"));

        var bad = await new HttpRegistryValidator("AR", "https://registry.test/v1", null, failing).LookupTaxStatusAsync("123");
        Assert.That(bad.Found, Is.False);
    }

    [Test]
    public void WhatsAppConcierge_RoutesIntentsAndVerifiesHmac()
    {
        Assert.That(WhatsAppConcierge.Route("Hola"), Is.EqualTo(WhatsAppIntent.Help));
        Assert.That(WhatsAppConcierge.Route("mi QR por favor"), Is.EqualTo(WhatsAppIntent.Qr));
        Assert.That(WhatsAppConcierge.Route("Vencimientos F.931"), Is.EqualTo(WhatsAppIntent.DueDates));
        Assert.That(WhatsAppConcierge.Route("estado de pago"), Is.EqualTo(WhatsAppIntent.Status));
        Assert.That(WhatsAppConcierge.Route("???"), Is.EqualTo(WhatsAppIntent.Unknown));
        Assert.That(WhatsAppConcierge.Route(null), Is.EqualTo(WhatsAppIntent.Unknown));

        var body = Encoding.UTF8.GetBytes("{}");
        var sig = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), body));
        Assert.That(WhatsAppConcierge.VerifySignature(Secret, body, sig), Is.True);
        Assert.That(WhatsAppConcierge.VerifySignature(Secret, body, "sha256=00"), Is.False);
        Assert.That(WhatsAppConcierge.VerifySignature(Secret, body, "sha256=zz"), Is.False);
        Assert.That(WhatsAppConcierge.VerifySignature(Secret, body, null), Is.False);
        Assert.That(WhatsAppConcierge.VerifySignature("", body, sig), Is.False);

        foreach (var loc in new[] { "es", "pt", "en" })
        {
            Assert.That(WhatsAppConcierge.HelpText(loc), Is.Not.Empty);
            Assert.That(WhatsAppConcierge.NotLinkedText(loc), Is.Not.Empty);
            Assert.That(WhatsAppConcierge.QrText(loc, "u"), Does.Contain("u"));
            Assert.That(WhatsAppConcierge.MediaReceivedText(loc, "u"), Does.Contain("u"));
            var held = new PaymentClearanceDecision("t", "o", "Org", "2026-03", false, "HOLD", [], ["F30 missing"], DateTimeOffset.UtcNow);
            Assert.That(WhatsAppConcierge.StatusText(loc, held), Does.Contain("F30 missing"));
            Assert.That(WhatsAppConcierge.DueText(loc, held), Does.Contain("2026-03"));
        }
    }

    [Test]
    public async Task L2Endpoints_RegistryClauseLinkAndSignedWebhookFlow()
    {
        var sender = new CaptureSender();
        var (app, client) = await StartHostAsync(sender);
        await using var _ = app;
        using var __ = client;
        var admin = await LoginJwtAsync(client, "alice");
        var contractor = await LoginJwtAsync(client, "contractor1");

        using var reg = await client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/latam/registry/lookup", admin, new { countryCode = "AR", taxId = HostCuit }));
        Assert.That(reg.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await reg.Content.ReadAsStringAsync(), Does.Contain("\"found\":true"));

        using var clause = await client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/latam/verify-clause", admin,
            new { countryCode = "AR", text = "No Repetición CUIT 20-30123456-3", hostTaxId = HostCuit, ruleCode = "AR-ART-NOREP" }));
        Assert.That(await clause.Content.ReadAsStringAsync(), Does.Contain("\"isClean\":true"));

        using var empty = await client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/latam/verify-clause", admin, new { countryCode = "AR", text = "" }));
        Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

        using var badPhone = await client.SendAsync(AuthReq(HttpMethod.Post,
            "/api/v1/tenants/acme-plant/contractors/apex-contractors/whatsapp-link", admin, new { phone = "12" }));
        Assert.That(badPhone.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

        using var crossLink = await client.SendAsync(AuthReq(HttpMethod.Post,
            "/api/v1/tenants/acme-plant/contractors/solo-mendez/whatsapp-link", contractor, new { phone = "+54 9 11 5555 0000" }));
        Assert.That(crossLink.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        using var link = await client.SendAsync(AuthReq(HttpMethod.Post,
            "/api/v1/tenants/acme-plant/contractors/apex-contractors/whatsapp-link", admin, new { phone = "+54 9 11 5555 0000", locale = "es-AR" }));
        Assert.That(link.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // Unsigned / wrongly signed webhooks are rejected
        using var unsigned = await client.PostAsync("/webhooks/whatsapp", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.That(unsigned.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        // GET verification handshake
        using var hs = await client.GetAsync("/webhooks/whatsapp?hub.mode=subscribe&hub.verify_token=verify-me&hub.challenge=abc123");
        Assert.That(await hs.Content.ReadAsStringAsync(), Is.EqualTo("abc123"));
        using var hsBad = await client.GetAsync("/webhooks/whatsapp?hub.mode=subscribe&hub.verify_token=nope&hub.challenge=abc123");
        Assert.That(hsBad.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        await PostSignedAsync(client, "5491155550000", "text", "estado");
        await PostSignedAsync(client, "5491155550000", "text", "hola");
        await PostSignedAsync(client, "5491155550000", "document", null);
        await PostSignedAsync(client, "5491100000000", "text", "estado");
        var sent = await sender.WaitForAsync(4);
        Assert.That(sent[0].Text, Does.Contain("HABILITADO").Or.Contain("RETENIDO"));
        Assert.That(sent[1].Text, Does.Contain("Documenta GatePass"));
        Assert.That(sent[2].Text, Does.Contain("Archivo no aceptado"));
        Assert.That(sent[3].Text, Does.Contain("no está vinculado"));

        // A phone already linked to one contractor cannot be re-linked to another without revoking first
        using var conflict = await client.SendAsync(AuthReq(HttpMethod.Post,
            "/api/v1/tenants/acme-plant/contractors/solo-mendez/whatsapp-link", admin, new { phone = "+54 9 11 5555 0000" }));
        Assert.That(conflict.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));

        using var revokeCross = await client.SendAsync(AuthReq(HttpMethod.Delete,
            "/api/v1/tenants/acme-plant/contractors/apex-contractors/whatsapp-link/5491155550000", contractor));
        Assert.That(revokeCross.StatusCode, Is.AnyOf(HttpStatusCode.NoContent, HttpStatusCode.Forbidden));

        using var revoke = await client.SendAsync(AuthReq(HttpMethod.Delete,
            "/api/v1/tenants/acme-plant/contractors/apex-contractors/whatsapp-link/5491155550000", admin));
        Assert.That(revoke.StatusCode, Is.AnyOf(HttpStatusCode.NoContent, HttpStatusCode.NotFound));
        await PostSignedAsync(client, "5491155550000", "text", "estado");
        sent = await sender.WaitForAsync(5);
        Assert.That(sent[4].Text, Does.Contain("no está vinculado"));
    }

    private static async Task PostSignedAsync(HttpClient client, string from, string type, string? text)
    {
        var msg = text is null
            ? new { from, type }
            : (object)new { from, type, text = new { body = text } };
        var json = JsonSerializer.Serialize(new { entry = new[] { new { changes = new[] { new { value = new { messages = new[] { msg } } } } } } });
        var bytes = Encoding.UTF8.GetBytes(json);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/webhooks/whatsapp") { Content = new ByteArrayContent(bytes) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), bytes)));
        using var resp = await client.SendAsync(req);
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private sealed class CaptureSender : IWhatsAppSender
    {
        private readonly List<(string To, string Text)> _sent = [];

        public Task SendTextAsync(string toPhone, string text, CancellationToken ct = default)
        {
            lock (_sent)
            {
                _sent.Add((toPhone, text));
            }

            return Task.CompletedTask;
        }

        public async Task<List<(string To, string Text)>> WaitForAsync(int count)
        {
            for (var i = 0; i < 100; i++)
            {
                lock (_sent)
                {
                    if (_sent.Count >= count)
                    {
                        return [.. _sent];
                    }
                }

                await Task.Delay(50);
            }

            lock (_sent)
            {
                return [.. _sent];
            }
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartHostAsync(IWhatsAppSender sender)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MongoDb"] = "",
            ["BlobStorage:ServiceUrl"] = "",
            ["Auth:Jwt:SigningKey"] = "latam-l2-integration-test-jwt-signing-key-32-bytes!",
            ["ExpiryAlerts:Enabled"] = "false",
            ["WhatsApp:AppSecret"] = Secret,
            ["WhatsApp:VerifyToken"] = "verify-me"
        });

        var (bus, _, blobOptions, usesMongo) = builder.AddDocumentaServices();
        builder.Services.AddSingleton(sender);
        var app = builder.Build();

        app.Services.GetRequiredService<Documenta.Domain.Documents.DocumentCommandHandlers>().RegisterOn(bus);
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
