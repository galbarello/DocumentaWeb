using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Documenta.Web.Components.Pages;
using Documenta.Web.Localization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class WebEndpointsAndCoverageTests
{
    private const string TenantId = "acme-plant";

    private static async Task<(WebApplication App, HttpClient Client)> StartFullInMemoryHostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MongoDb"] = "",
            ["BlobStorage:ServiceUrl"] = "",
            ["Auth:Jwt:SigningKey"] = "full-integration-test-jwt-signing-key-at-least-32-bytes!",
            ["Notifications:AllowLoopbackWebhooks"] = "true",
            ["ExpiryAlerts:Enabled"] = "false"
        });

        var (bus, authOptions, blobOptions, usesMongo) = builder.AddDocumentaServices();
        var app = builder.Build();

        app.Services.GetRequiredService<DocumentCommandHandlers>().RegisterOn(bus);
        app.Services.GetRequiredService<GatePassReadModelProjector>().RegisterOn(bus);
        app.Services.GetRequiredService<GatePassCommandHandlers>().RegisterOn(bus);
        app.Services.GetRequiredService<GateCheckCommandHandlers>().RegisterOn(bus);

        app.UseBaselineSecurityHeaders();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapWebCookieAuthEndpoints();
        app.MapGatePassJwks();
        app.MapOidcChallengeEndpoint(authOptions);
        app.MapHealthAndDocumentApiEndpoints(usesMongo, blobOptions);

        var apiV1 = app.MapGroup("/api/v1");
        apiV1.MapApiV1AuthAndEvidence(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapGatePassApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapGatePassPhase3ApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapIdentityApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapCommercialApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapPhase7ApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
        apiV1.MapByoaiApiV1(ServiceCollectionExtensions.ApiAuthSchemes);

        await app.StartAsync();
        await app.Services.GetRequiredService<SampleDataSeeder>().SeedAsync();
        await app.Services.GetRequiredService<GatePassSampleSeeder>().SeedAsync();

        var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        return (app, client);
    }

    private static async Task<string> LoginJwtAsync(HttpClient client, string username, string password = "documenta")
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/token", new TokenLoginRequest(username, password));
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

    [Test]
    public async Task FullWebHost_ExercisesAuthEvidenceHealthDocumentsIdentityCommercialPhase7AndByoaiApis()
    {
        var (app, client) = await StartFullInMemoryHostAsync();
        await using var _ = app;
        using var __ = client;

        // 1. Health, OIDC disabled redirect, and seeded Document APIs
        Assert.That((await client.GetAsync("/health/live")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetAsync("/health/ready")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetAsync("/api/documents")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetAsync("/api/events")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetAsync($"/api/documents/{Guid.NewGuid()}")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

        using var noRedirectHandler = new HttpClientHandler { AllowAutoRedirect = false };
        using var rawClient = new HttpClient(noRedirectHandler) { BaseAddress = client.BaseAddress };
        var oidcRes = await rawClient.GetAsync("/auth/oidc-login");
        Assert.That(oidcRes.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));

        // 2. JWT Token, Refresh, Me, Revoke + SanitizeReturnUrl
        Assert.That(WebAuthAndEvidenceEndpoints.SanitizeReturnUrl("/host/ai"), Is.EqualTo("/host/ai"));
        Assert.That(WebAuthAndEvidenceEndpoints.SanitizeReturnUrl("//evil.com"), Is.EqualTo("/"));

        var tokenResp = await client.PostAsJsonAsync("/api/v1/auth/token", new TokenLoginRequest("alice", "documenta"));
        using var tokenJson = JsonDocument.Parse(await tokenResp.Content.ReadAsStringAsync());
        var aliceJwt = tokenJson.RootElement.GetProperty("accessToken").GetString()!;
        var refreshTok = tokenJson.RootElement.GetProperty("refreshToken").GetString()!;

        var meResp = await client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/auth/me", aliceJwt));
        Assert.That(meResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var refreshResp = await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(refreshTok));
        Assert.That(refreshResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var refJson = JsonDocument.Parse(await refreshResp.Content.ReadAsStringAsync());
        var nextRefresh = refJson.RootElement.GetProperty("refreshToken").GetString()!;
        Assert.That((await client.PostAsJsonAsync("/api/v1/auth/revoke", new RefreshTokenRequest(nextRefresh))).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        var bobJwt = await LoginJwtAsync(client, "bob");

        // 3. Identity & Invitations API (IdentityEndpoints)
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/users", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var inviteResp = await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/invitations", aliceJwt, new
        {
            email = "newcontractor@apex.example",
            targetDisplayName = "New Contractor",
            gatePassRoles = new[] { GatePassRole.ContractorAdmin },
            contractorOrgId = "apex-contractors",
            expiresInHours = 48
        }));
        Assert.That(inviteResp.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var invDoc = JsonDocument.Parse(await inviteResp.Content.ReadAsStringAsync());
        var rawToken = invDoc.RootElement.GetProperty("rawToken").GetString()!;

        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/invitations", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetAsync($"/api/v1/invitations/{rawToken}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var redeemResp = await client.PostAsJsonAsync($"/api/v1/invitations/{rawToken}/redeem", new
        {
            username = "new.contractor",
            displayName = "New Contractor",
            password = "StrongPassword123!"
        });
        Assert.That(redeemResp.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        var toggleActiveResp = await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/users/new.contractor/status", aliceJwt, new { isActive = false }));
        Assert.That(toggleActiveResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // Create and revoke a second invitation
        var inv2Resp = await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/invitations", aliceJwt, new
        {
            email = "revoke@apex.example",
            targetDisplayName = "Revoke Me",
            gatePassRoles = new[] { GatePassRole.ContractorWorker },
            contractorOrgId = "apex-contractors"
        }));
        using var inv2Doc = JsonDocument.Parse(await inv2Resp.Content.ReadAsStringAsync());
        var inv2Id = inv2Doc.RootElement.GetProperty("invitation").GetProperty("id").GetGuid();
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/invitations/{inv2Id}/revoke", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // 4. Commercial Endpoints (Webhooks + Audit Bundle + CSV Exports)
        var whResp = await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/webhooks", aliceJwt, new
        {
            name = "Test Hook",
            targetUrl = "https://hooks.example.com/gatepass",
            events = new[] { NotificationEventType.GateAccessDenied }
        }));
        Assert.That(whResp.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var whDoc = JsonDocument.Parse(await whResp.Content.ReadAsStringAsync());
        var whId = whDoc.RootElement.GetProperty("subscription").GetProperty("id").GetGuid();

        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/webhooks", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/webhooks/deliveries", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Delete, $"/api/v1/tenants/{TenantId}/webhooks/{whId}", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/exports/audit-bundle.zip", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/exports/gate-logs.csv", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/exports/muster.csv", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // 5. Evidence upload/download + Phase 7 APIs (AI Pre-Verify, Policy Ack, Equipment Pre-Use Check)
        using var form = new MultipartFormDataContent();
        var pdfBytes = Encoding.UTF8.GetBytes("%PDF-1.4\nPolicy No: POL-API-999\nCUIT: 30-71234567-9\nValid Until: 2028-10-10");
        var fileContent = new ByteArrayContent(pdfBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(fileContent, "file", "cert.pdf");
        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/evidence") { Content = form };
        uploadReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", aliceJwt);
        var uploadResp = await client.SendAsync(uploadReq);
        Assert.That(uploadResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var blobDoc = JsonDocument.Parse(await uploadResp.Content.ReadAsStringAsync());
        var storageKey = blobDoc.RootElement.GetProperty("storageKey").GetString()!;
        var sha = blobDoc.RootElement.GetProperty("sha256Hex").GetString()!;

        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/evidence/{storageKey}", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var readStore = app.Services.GetRequiredService<IGatePassReadStore>();
        var worker = (await readStore.GetWorkersAsync(TenantId))[0];
        var eq = (await readStore.GetEquipmentAsync(TenantId))[0];

        var credResp = await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/credentials", aliceJwt, new
        {
            contractorOrgId = worker.ContractorOrgId,
            subjectScope = RuleSubjectScope.Worker,
            subjectId = worker.Id.ToString(),
            ruleCode = "WORK-AT-HEIGHT-INS",
            storageKey,
            sha256Hex = sha,
            fileName = "cert.pdf",
            contentType = "application/pdf",
            policyNumber = "POL-OTHER-1",
            issuedAtUtc = DateTimeOffset.UtcNow.AddDays(-2),
            expiresAtUtc = DateTimeOffset.UtcNow.AddDays(90)
        }));
        Assert.That(credResp.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var credDoc = JsonDocument.Parse(await credResp.Content.ReadAsStringAsync());
        var credId = credDoc.RootElement.GetProperty("id").GetGuid();

        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/credentials/{credId}/preverify", bobJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/credentials/{credId}/preverify", bobJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var policyId = Guid.NewGuid();
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/workers/{worker.Id}/policies/{policyId}/acknowledge", aliceJwt,
            new AcknowledgePolicyRequest("Site Safety SOP", 1)))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var checkResp = await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/equipment/{eq.Id}/preuse-checks", aliceJwt,
            new RecordPreUseCheckRequest([new ChecklistItemAnswer("BRAKES", "Brakes", true, true)])));
        Assert.That(checkResp.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/equipment/{eq.Id}/preuse-checks", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // 6. BYOAI Endpoints (GET / PUT / TEST / DELETE)
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/ai/config", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Put, $"/api/v1/tenants/{TenantId}/ai/config", aliceJwt,
            new UpdateTenantAiConfigRequest(AiProviderKind.Ollama, "http://ai-model:11434", "documenta-ocr", null)))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Delete, $"/api/v1/tenants/{TenantId}/ai/config", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/tenants/{TenantId}/ai/test", aliceJwt))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public void HostUsers_Login_And_RedeemInvite_RenderCleanlyInBunit()
    {
        var authOptions = new AuthOptions();
        var dir = new InMemoryTenantDirectory(authOptions);
        var invites = new InvitationService(dir);
        var hostAdmin = new TenantActorContext(
            "alice", "Alice Chen", TenantId, null, null, [TenantId],
            new HashSet<GatePassRole> { GatePassRole.HostAdmin });

        using var ctx = new BunitContext();
        ctx.Services.AddSingleton(authOptions);
        ctx.Services.AddSingleton<ITenantDirectory>(dir);
        ctx.Services.AddSingleton(new UserDirectory(authOptions, dir));
        ctx.Services.AddSingleton(invites);
        ctx.Services.AddSingleton<IUiLocalizer, UiLocalizer>();
        ctx.Services.AddSingleton<ICurrentActorService>(new StaticCurrentActorService(
            new ActorContext("alice", "Alice Chen", DocumentRole.Editor), isAuthenticated: true, hostAdmin));

        var usersCut = ctx.Render<HostUsers>();
        Assert.That(usersCut.Markup, Does.Contain("Users"));

        var loginCut = ctx.Render<Login>();
        Assert.That(loginCut.Markup, Does.Contain("Sign In"));

        var redeemCut = ctx.Render<RedeemInvite>(p => p.Add(x => x.Token, "invalid-token"));
        Assert.That(redeemCut.Markup, Does.Contain("Invitation"));
    }

    [Test]
    public async Task PluggableDocumentPreVerifier_SupportsGeminiMultimodalPayload()
    {
        var store = new InMemoryTenantAiConfigStore();
        var options = new AiPreVerificationOptions();
        var protector = new AiSecretProtector("unit-test-gemini-master-key-32-bytes!"u8.ToArray());
        var configService = new TenantAiConfigService(store, options, protector);
        var hostAdmin = new TenantActorContext(
            "alice", "Alice Chen", TenantId, null, null, [TenantId],
            new HashSet<GatePassRole> { GatePassRole.HostAdmin });

        await configService.SaveTenantConfigAsync(
            TenantId,
            new UpdateTenantAiConfigRequest(AiProviderKind.Gemini, null, "gemini-2.5-flash", "AIza-test-key-1234"),
            hostAdmin);

        var geminiJson = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[]
                        {
                            new
                            {
                                text = JsonSerializer.Serialize(new
                                {
                                    policyNumber = "POL-GEM-2026",
                                    taxId = "30-71234567-9",
                                    expiresAtUtc = "2028-12-01",
                                    keywords = new[] { "insurance" },
                                    confidenceScore = 0.91,
                                    summary = "Gemini extracted certificate."
                                })
                            }
                        }
                    }
                }
            }
        });

        using var handler = new SingleResponseHandler(geminiJson);
        var verifier = new PluggableDocumentPreVerifier(
            options,
            configService,
            new LocalHeuristicPreVerifier(),
            new SingleHttpClientFactory(handler),
            NullLogger<PluggableDocumentPreVerifier>.Instance);

        var req = new DocumentPreVerificationRequest(
            Guid.NewGuid(), TenantId, "WORK-AT-HEIGHT-INS", "cert.pdf", "application/pdf",
            Encoding.UTF8.GetBytes("%PDF-1.4 sample"), "POL-GEM-2026",
            new DateTimeOffset(2028, 12, 1, 0, 0, 0, TimeSpan.Zero), "Worker");

        var res = await verifier.AnalyzeAsync(req);
        Assert.That(res.Provider, Is.EqualTo("gemini:gemini-2.5-flash"));
        Assert.That(res.ExtractedPolicyNumber, Is.EqualTo("POL-GEM-2026"));
        Assert.That(res.Mismatches, Is.Empty);
    }

    private sealed class SingleResponseHandler(string jsonBody) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            });
    }

    private sealed class SingleHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
