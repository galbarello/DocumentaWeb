using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class GatePassSecurityPenetrationTests
{
    private const string TenantA = "acme-plant";
    private const string TenantB = "beta-refinery";

    private sealed class PenTestHost : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Client { get; init; }
        public required InMemoryBus Bus { get; init; }
        public required InMemoryGatePassReadStore ReadStore { get; init; }
        public required InMemoryExpiryAlertStore AlertStore { get; init; }
        public required ExpiryAlertEvaluator AlertEvaluator { get; init; }
        public required JwtTokenService JwtService { get; init; }
        public required UserDirectory Users { get; init; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private static async Task<PenTestHost> StartHostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var jwtOptions = new JwtOptions
        {
            Issuer = "documenta-pentest",
            Audience = "documenta-api",
            SigningKey = "phase5-pentest-signing-key-with-at-least-32-bytes!",
            AccessTokenMinutes = 30,
            RefreshTokenDays = 7
        };

        var users = AuthOptions.DefaultDemoUsers.ToList();
        users.Add(new LocalUserAccount
        {
            Username = "beta-admin",
            Password = "documenta",
            DisplayName = "Beta Host Admin",
            Role = DocumentRole.Admin,
            TenantId = TenantB,
            GatePassRoles = [GatePassRole.HostAdmin, GatePassRole.HostComplianceReviewer]
        });
        users.Add(new LocalUserAccount
        {
            Username = "beta-gate",
            Password = "documenta",
            DisplayName = "Beta Gate Guard",
            Role = DocumentRole.Viewer,
            TenantId = TenantB,
            AssignedSiteId = "beta-site",
            GatePassRoles = [GatePassRole.GateController]
        });

        var authOptions = new AuthOptions { Users = users, Jwt = jwtOptions };
        var directory = new UserDirectory(authOptions);
        var jwtKey = jwtOptions.ResolveSigningKeyBytes(allowEphemeralFallback: false);
        var refreshStore = new InMemoryRefreshTokenStore();
        var jwtService = new JwtTokenService(jwtOptions, jwtKey, refreshStore, directory);

        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        new GatePassReadModelProjector(readStore).RegisterOn(bus);

        var keyStore = new InMemoryTenantSigningKeyStore();
        var alertStore = new InMemoryExpiryAlertStore();
        var blobStore = new InMemoryBlobStorage(new BlobStorageOptions());

        var clearanceEvaluator = new ClearanceEvaluator(readStore);
        var tokenService = new GateQrTokenService(keyStore, readStore, clearanceEvaluator);
        var gateCheckService = new GateCheckService(bus, readStore, clearanceEvaluator, tokenService, eventStore);
        var alertEvaluator = new ExpiryAlertEvaluator(readStore, alertStore);

        var gpHandlers = new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore));
        gpHandlers.RegisterOn(bus);

        new GateCheckCommandHandlers(new Repository<GateCheckAggregate>(eventStore)).RegisterOn(bus);

        const string ApiSchemes = $"{JwtBearerDefaults.AuthenticationScheme},{CookieAuthenticationDefaults.AuthenticationScheme}";
        builder.Services.AddSingleton<IBus>(bus);
        builder.Services.AddSingleton<ISender>(bus);
        builder.Services.AddSingleton<IEventStore>(eventStore);
        builder.Services.AddSingleton<IGatePassReadStore>(readStore);
        builder.Services.AddSingleton<ITenantSigningKeyStore>(keyStore);
        builder.Services.AddSingleton<IExpiryAlertStore>(alertStore);
        builder.Services.AddSingleton<IBlobStorage>(blobStore);
        builder.Services.AddSingleton(clearanceEvaluator);
        builder.Services.AddSingleton(tokenService);
        builder.Services.AddSingleton(gateCheckService);
        builder.Services.AddSingleton(alertEvaluator);
        builder.Services.AddSingleton<GateQrRenderer>();
        builder.Services.AddSingleton(directory);
        builder.Services.AddSingleton(jwtService);

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddCookie()
            .AddJwtBearer(o => o.TokenValidationParameters = jwtService.CreateValidationParameters());
        builder.Services.AddAuthorization();

        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
                context.Response.Headers.TryAdd("X-Frame-Options", "DENY");
                context.Response.Headers.TryAdd("Referrer-Policy", "no-referrer");
                context.Response.Headers.TryAdd("Permissions-Policy", "camera=(self), geolocation=(), microphone=()");
                return Task.CompletedTask;
            });
            await next();
        });

        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGatePassJwks();
        var apiV1 = app.MapGroup("/api/v1");
        apiV1.MapGatePassApiV1(ApiSchemes);
        apiV1.MapGatePassPhase3ApiV1(ApiSchemes);
        apiV1.MapGet("/tenants/{tenantId}/evidence/{*storageKey}", async (
            string tenantId, string storageKey, HttpContext http, IBlobStorage blobs, CancellationToken ct) =>
        {
            var actor = http.User.ToTenantActorContext();
            try
            {
                TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
                var blob = await blobs.GetAsync(tenantId, storageKey, ct);
                return blob is null ? Results.NotFound() : Results.File(blob.Content, blob.ContentType, blob.FileName);
            }
            catch (DomainError ex) when (ex.Name == "tenant-forbidden")
            {
                return Results.Json(new { Code = ex.Name, Error = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (DomainError ex)
            {
                return Results.BadRequest(new { Code = ex.Name, Error = ex.Message });
            }
        }).RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = ApiSchemes });

        await app.StartAsync();
        var baseUrl = app.Urls.First();

        return new PenTestHost
        {
            App = app,
            Client = new HttpClient { BaseAddress = new Uri(baseUrl) },
            Bus = bus,
            ReadStore = readStore,
            AlertStore = alertStore,
            AlertEvaluator = alertEvaluator,
            JwtService = jwtService,
            Users = directory
        };
    }

    private static async Task<string> MintJwtAsync(PenTestHost host, string username)
    {
        var user = host.Users.AuthenticateFull(username, "documenta")!;
        var pair = await host.JwtService.IssueTokenPairAsync(user);
        return pair.AccessToken;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? jwt, object? body = null)
    {
        using var req = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(jwt))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        }
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }
        return await client.SendAsync(req);
    }

    [Test]
    public async Task CrossTenant_HorizontalContractor_TokenReplay_AndSecurityHeaders_AreEnforced()
    {
        await using var host = await StartHostAsync();
        await new GatePassSampleSeeder(host.Bus, host.ReadStore).SeedAsync();
        await host.AlertEvaluator.SweepTenantAsync(TenantA);

        var workers = await host.ReadStore.GetWorkersAsync(TenantA, "apex-contractors");
        var juan = workers.First(w => w.FullName.Contains("Juan"));
        var ladder = (await host.ReadStore.GetEquipmentAsync(TenantA, "apex-contractors")).First();
        var alert = (await host.AlertStore.GetAlertsAsync(TenantA)).First();

        var betaAdminJwt = await MintJwtAsync(host, "beta-admin");
        var betaGateJwt = await MintJwtAsync(host, "beta-gate");
        var soloJwt = await MintJwtAsync(host, "solo1");
        var contractorApexJwt = await MintJwtAsync(host, "contractor1");
        var aliceJwt = await MintJwtAsync(host, "alice");
        var bobJwt = await MintJwtAsync(host, "bob");
        var gate1Jwt = await MintJwtAsync(host, "gate1");

        // 1. Cross-tenant penetration battery: beta-admin must receive 403 on EVERY acme-plant endpoint
        (HttpMethod Method, string Url, object? Body)[] crossTenantAttacks =
        [
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/summary", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/profiles", null),
            (HttpMethod.Post, $"/api/v1/tenants/{TenantA}/profiles", new { code = "evil", name = "Evil", description = "x" }),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/contractors", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers/{juan.Id}/clearance", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers/{juan.Id}/qr", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers/{juan.Id}/qr.svg", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers/{juan.Id}/qr.png", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/equipment", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/equipment/{ladder.Id}/clearance", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/equipment/{ladder.Id}/qr.svg", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/credentials", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/gate/revocations", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/gate/logs", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/gate/muster", null),
            (HttpMethod.Post, $"/api/v1/tenants/{TenantA}/gate/scan", new { token = "a.b.c", siteId = "plant-north", gateId = "g1", direction = 0 }),
            (HttpMethod.Post, $"/api/v1/tenants/{TenantA}/gate/scans/sync", new { scans = Array.Empty<object>() }),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/alerts/expiry", null),
            (HttpMethod.Post, $"/api/v1/tenants/{TenantA}/alerts/expiry/sweep", new { }),
            (HttpMethod.Post, $"/api/v1/tenants/{TenantA}/alerts/expiry/{alert.Id}/acknowledge", new { }),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/evidence/tenants/acme-plant/file.pdf", null)
        ];

        foreach (var (method, url, body) in crossTenantAttacks)
        {
            using var resp = await SendAsync(host.Client, method, url, betaAdminJwt, body);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                $"Cross-tenant attack {method} {url} must return 403 Forbidden, got {(int)resp.StatusCode}");
        }

        // 2. Horizontal contractor isolation (solo1 attacking apex-contractors inside SAME tenant acme-plant)
        (HttpMethod Method, string Url, object? Body)[] horizontalAttacks =
        [
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers?contractorOrgId=apex-contractors", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers/{juan.Id}/clearance", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers/{juan.Id}/qr", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/equipment/{ladder.Id}/qr.svg", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/alerts/expiry?contractorOrgId=apex-contractors", null),
            (HttpMethod.Post, $"/api/v1/tenants/{TenantA}/alerts/expiry/{alert.Id}/acknowledge", new { }),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/gate/logs", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/gate/muster", null),
            (HttpMethod.Get, $"/api/v1/tenants/{TenantA}/gate/revocations", null)
        ];

        foreach (var (method, url, body) in horizontalAttacks)
        {
            using var resp = await SendAsync(host.Client, method, url, soloJwt, body);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                $"Horizontal escalation {method} {url} must return 403 Forbidden, got {(int)resp.StatusCode}");
        }

        // 3. Cross-tenant QR replay: Mint valid acme-plant QR token for Juan, replay against beta-refinery gate scan -> DENIED
        using var qrResp = await SendAsync(host.Client, HttpMethod.Get, $"/api/v1/tenants/{TenantA}/workers/{juan.Id}/qr?siteId=plant-north", contractorApexJwt);
        Assert.That(qrResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var qrJson = await qrResp.Content.ReadFromJsonAsync<JsonElement>();
        var juanToken = qrJson.GetProperty("token").GetString()!;

        using var replayResp = await SendAsync(host.Client, HttpMethod.Post, $"/api/v1/tenants/{TenantB}/gate/scan", betaGateJwt,
            new { token = juanToken, siteId = "beta-site", gateId = "gate-b1", direction = 0 });
        Assert.That(replayResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var replayBody = await replayResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(replayBody.GetProperty("isGranted").GetBoolean(), Is.False);
        Assert.That(replayBody.GetProperty("outcome").GetString(), Is.EqualTo("DENIED"));

        // 4. Revoked BadgeVersion replay: Suspend Juan (BadgeVersion 1 -> 2), replay old v1 token on acme-plant -> DENIED
        using var suspendResp = await SendAsync(host.Client, HttpMethod.Post, $"/api/v1/tenants/{TenantA}/workers/{juan.Id}/status", bobJwt,
            new { status = SubjectStatus.Suspended, reason = "Safety violation" });
        Assert.That(suspendResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var staleScan = await SendAsync(host.Client, HttpMethod.Post, $"/api/v1/tenants/{TenantA}/gate/scan", gate1Jwt,
            new { token = juanToken, siteId = "plant-north", gateId = "main-gate", direction = 0 });
        var staleBody = await staleScan.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(staleBody.GetProperty("isGranted").GetBoolean(), Is.False);
        Assert.That(staleBody.GetProperty("outcome").GetString(), Is.EqualTo("DENIED"));

        // 5. Evidence path-traversal attack blocked (400/403/404, never 200)
        using var traversalResp = await SendAsync(host.Client, HttpMethod.Get, $"/api/v1/tenants/{TenantA}/evidence/..%2Fbeta-refinery%2Fsecret.pdf", aliceJwt);
        Assert.That((int)traversalResp.StatusCode, Is.GreaterThanOrEqualTo(400));

        // 6. Baseline HTTP security headers present
        using var hdrResp = await SendAsync(host.Client, HttpMethod.Get, $"/api/v1/tenants/{TenantA}/summary", aliceJwt);
        Assert.That(hdrResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(hdrResp.Headers.GetValues("X-Content-Type-Options"), Contains.Item("nosniff"));
        Assert.That(hdrResp.Headers.GetValues("X-Frame-Options"), Contains.Item("DENY"));
        Assert.That(hdrResp.Headers.GetValues("Referrer-Policy"), Contains.Item("no-referrer"));
        Assert.That(string.Join(" ", hdrResp.Headers.GetValues("Permissions-Policy")), Does.Contain("camera=(self)"));
    }
}
