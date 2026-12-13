using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class GatePassPhase3ApiTests
{
    private const string TenantId = "acme-plant";
    private const string OtherTenantId = "beta-refinery";

    private static readonly TenantActorContext HostAdminActor = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ReviewerActor = new(
        "bob", "Bob Martinez", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext ContractorApexActor = new(
        "contractor1", "Elena Rojas", null, "apex-contractors", null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    private sealed class ApiTestHost : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Client { get; init; }
        public required InMemoryBus Bus { get; init; }
        public required InMemoryEventStore EventStore { get; init; }
        public required InMemoryGatePassReadStore ReadStore { get; init; }
        public required InMemoryTenantSigningKeyStore KeyStore { get; init; }
        public required JwtTokenService JwtService { get; init; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private static async Task<ApiTestHost> StartTestHostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var jwtOptions = new JwtOptions
        {
            Issuer = "documenta-test",
            Audience = "documenta-api",
            SigningKey = "phase3-api-test-signing-key-with-at-least-32-bytes",
            AccessTokenMinutes = 30,
            RefreshTokenDays = 7
        };

        var authUsers = AuthOptions.DefaultDemoUsers.ToList();
        authUsers.Add(new LocalUserAccount
        {
            Username = "gate-north",
            Password = "documenta",
            DisplayName = "North Gate Controller",
            TenantId = TenantId,
            AssignedSiteId = "plant-north",
            GatePassRoles = [GatePassRole.GateController]
        });
        authUsers.Add(new LocalUserAccount
        {
            Username = "gate-all",
            Password = "documenta",
            DisplayName = "All Sites Gate Controller",
            TenantId = TenantId,
            AssignedSiteId = null,
            GatePassRoles = [GatePassRole.GateController]
        });
        authUsers.Add(new LocalUserAccount
        {
            Username = "beta-admin",
            Password = "documenta",
            DisplayName = "Beta Host Admin",
            TenantId = OtherTenantId,
            GatePassRoles = [GatePassRole.HostAdmin]
        });

        var authOptions = new AuthOptions
        {
            EnableDemoSignIn = true,
            Jwt = jwtOptions,
            Users = authUsers
        };

        var signingKeyBytes = jwtOptions.ResolveSigningKeyBytes(allowEphemeralFallback: false);
        var directory = new UserDirectory(authOptions);
        var refreshStore = new InMemoryRefreshTokenStore();
        var jwtService = new JwtTokenService(jwtOptions, signingKeyBytes, refreshStore, directory);

        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        var keyStore = new InMemoryTenantSigningKeyStore();
        var projector = new GatePassReadModelProjector(readStore);
        projector.RegisterOn(bus);

        var gpHandlers = new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore));
        gpHandlers.RegisterOn(bus);

        var gateHandlers = new GateCheckCommandHandlers(new Repository<GateCheckAggregate>(eventStore));
        gateHandlers.RegisterOn(bus);

        const string apiAuthSchemes = $"{JwtBearerDefaults.AuthenticationScheme},{CookieAuthenticationDefaults.AuthenticationScheme}";

        builder.Services.AddSingleton(authOptions);
        builder.Services.AddSingleton(jwtOptions);
        builder.Services.AddSingleton(directory);
        builder.Services.AddSingleton<IRefreshTokenStore>(refreshStore);
        builder.Services.AddSingleton(jwtService);
        builder.Services.AddSingleton(bus);
        builder.Services.AddSingleton<IBus>(bus);
        builder.Services.AddSingleton<IPublisher>(bus);
        builder.Services.AddSingleton<ISender>(bus);
        builder.Services.AddSingleton<IEventStore>(eventStore);
        builder.Services.AddSingleton<IGatePassReadStore>(readStore);
        builder.Services.AddSingleton<ITenantSigningKeyStore>(keyStore);
        builder.Services.AddSingleton<IExpiryAlertStore, InMemoryExpiryAlertStore>();
        builder.Services.AddSingleton<ExpiryAlertEvaluator>();
        builder.Services.AddSingleton(typeof(IRepository<>), typeof(Repository<>));
        builder.Services.AddSingleton<ClearanceEvaluator>();
        builder.Services.AddSingleton<GateQrTokenService>();
        builder.Services.AddSingleton<GateCheckCommandHandlers>(gateHandlers);
        builder.Services.AddSingleton<GateCheckService>();
        builder.Services.AddSingleton<GateQrRenderer>();
        builder.Services.AddSingleton<GatePassSampleSeeder>();

        builder.Services.AddAntiforgery();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Events.OnRedirectToLogin = context =>
                {
                    if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return Task.CompletedTask;
                    }

                    context.Response.Redirect(context.RedirectUri);
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return Task.CompletedTask;
                    }

                    context.Response.Redirect(context.RedirectUri);
                    return Task.CompletedTask;
                };
            })
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = jwtService.CreateValidationParameters();
            });
        builder.Services.AddAuthorization();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();

        app.MapGatePassJwks();
        var apiV1 = app.MapGroup("/api/v1");
        apiV1.MapGatePassApiV1(apiAuthSchemes);
        apiV1.MapGatePassPhase3ApiV1(apiAuthSchemes);

        await app.StartAsync();

        var seeder = app.Services.GetRequiredService<GatePassSampleSeeder>();
        await seeder.SeedAsync();

        var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        return new ApiTestHost
        {
            App = app,
            Client = client,
            Bus = bus,
            EventStore = eventStore,
            ReadStore = readStore,
            KeyStore = keyStore,
            JwtService = jwtService
        };
    }

    private static async Task<HttpRequestMessage> CreateAuthedRequestAsync(
        ApiTestHost host,
        HttpMethod method,
        string path,
        string username)
    {
        var user = host.App.Services.GetRequiredService<UserDirectory>().AuthenticateFull(username, "documenta");
        Assert.That(user, Is.Not.Null, $"User '{username}' not found.");
        var pair = await host.JwtService.IssueTokenPairAsync(user!);
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pair.AccessToken);
        return req;
    }

    private static async Task<(Guid JuanId, Guid MariaId, Guid SoloId, Guid LadderId)> GetSeededIdsAsync(ApiTestHost host)
    {
        var workers = await host.ReadStore.GetWorkersAsync(TenantId);
        var juan = workers.Single(w => w.FullName == "Juan Perez");
        var maria = workers.Single(w => w.FullName == "Maria Gomez");
        var solo = workers.Single(w => w.FullName.Contains("Carlos Mendez", StringComparison.Ordinal));
        var equipment = await host.ReadStore.GetEquipmentAsync(TenantId);
        var ladder = equipment.Single(e => e.Label.Contains("Ladder", StringComparison.Ordinal));
        return (juan.Id, maria.Id, solo.Id, ladder.Id);
    }

    [Test]
    public async Task JwksEndpoint_ServesPublicEs256Key_RejectsBadSlug_AndDoesNotMintUnknownTenants()
    {
        await using var host = await StartTestHostAsync();

        // 1. Invalid slug -> 400 Bad Request
        using (var badSlugResp = await host.Client.GetAsync("/.well-known/gate-jwks/Invalid_Slug!"))
        {
            Assert.That(badSlugResp.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        // 2. Unknown valid slug -> 200 OK with empty keys: [] and no key minted in store
        using (var unknownResp = await host.Client.GetAsync("/.well-known/gate-jwks/unknown-tenant"))
        {
            Assert.That(unknownResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var emptyJwks = await unknownResp.Content.ReadFromJsonAsync<JsonWebKeySetDto>();
            Assert.That(emptyJwks, Is.Not.Null);
            Assert.That(emptyJwks!.Keys, Is.Empty);
            var storedKeys = await host.KeyStore.GetKeysAsync("unknown-tenant");
            Assert.That(storedKeys, Is.Empty);
        }

        // 3. Known seeded tenant -> 200 OK anonymously, valid public JWK only, verifies issued token signature
        using var jwksResp = await host.Client.GetAsync($"/.well-known/gate-jwks/{TenantId}");
        Assert.That(jwksResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var rawJson = await jwksResp.Content.ReadAsStringAsync();
        Assert.That(rawJson, Does.Not.Contain("pkcs8").IgnoreCase);
        Assert.That(rawJson, Does.Not.Contain("private").IgnoreCase);

        using (var doc = JsonDocument.Parse(rawJson))
        {
            var firstKey = doc.RootElement.GetProperty("keys")[0];
            Assert.That(firstKey.TryGetProperty("d", out _), Is.False, "JWK must never expose private coordinate 'd'.");
        }

        var jwks = JsonSerializer.Deserialize<JsonWebKeySetDto>(rawJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.That(jwks, Is.Not.Null);
        Assert.That(jwks!.Keys, Has.Count.EqualTo(1));
        var jwk = jwks.Keys[0];
        Assert.That(jwk.Kty, Is.EqualTo("EC"));
        Assert.That(jwk.Crv, Is.EqualTo("P-256"));
        Assert.That(jwk.Use, Is.EqualTo("sig"));
        Assert.That(jwk.Alg, Is.EqualTo("ES256"));

        var (juanId, _, _, _) = await GetSeededIdsAsync(host);
        using var qrReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{juanId}/qr", "alice");
        using var qrResp = await host.Client.SendAsync(qrReq);
        Assert.That(qrResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var qrResult = await qrResp.Content.ReadFromJsonAsync<GateQrTokenResult>();
        Assert.That(qrResult, Is.Not.Null);
        Assert.That(qrResult!.KeyId, Is.EqualTo(jwk.Kid));

        // Verify token signature directly against public JWK x/y coordinates
        var parts = qrResult.Token.Split('.');
        Assert.That(parts, Has.Length.EqualTo(3));
        var signingInput = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
        var sigBytes = Base64Url.DecodeFromChars(parts[2]);

        using var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = Base64Url.DecodeFromChars(jwk.X),
                Y = Base64Url.DecodeFromChars(jwk.Y)
            }
        });
        var sigOk = ecdsa.VerifyData(signingInput, sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Assert.That(sigOk, Is.True);
    }

    [Test]
    public async Task QrEndpoints_ReturnJsonSvgAndPng_AndEnforceAuthOwnershipNotFoundAndConflict()
    {
        await using var host = await StartTestHostAsync();
        var (juanId, mariaId, soloId, ladderId) = await GetSeededIdsAsync(host);

        // Unauthenticated -> 401
        using (var unauth = await host.Client.GetAsync($"/api/v1/tenants/{TenantId}/workers/{juanId}/qr"))
        {
            Assert.That(unauth.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        // Owning contractor (contractor1 = apex-contractors) -> 200 JSON, SVG, PNG for worker
        using (var req = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{juanId}/qr?siteId=plant-north", "contractor1"))
        using (var resp = await host.Client.SendAsync(req))
        {
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var json = await resp.Content.ReadFromJsonAsync<GateQrTokenResult>();
            Assert.That(json, Is.Not.Null);
            Assert.That(json!.SubjectScope, Is.EqualTo(RuleSubjectScope.Worker));
            Assert.That(json.Label, Is.EqualTo("Juan Perez"));
        }

        using (var svgReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{juanId}/qr.svg", "contractor1"))
        using (var svgResp = await host.Client.SendAsync(svgReq))
        {
            Assert.That(svgResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(svgResp.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/svg+xml"));
            var svg = await svgResp.Content.ReadAsStringAsync();
            Assert.That(svg, Does.Contain("<svg"));
            Assert.That(svg, Does.Contain("</svg>"));
        }

        using (var pngReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{juanId}/qr.png", "contractor1"))
        using (var pngResp = await host.Client.SendAsync(pngReq))
        {
            Assert.That(pngResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(pngResp.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/png"));
            var bytes = await pngResp.Content.ReadAsByteArrayAsync();
            Assert.That(bytes.Length, Is.GreaterThan(100));
            Assert.That(bytes[0], Is.EqualTo(0x89));
            Assert.That(bytes[1], Is.EqualTo(0x50)); // 'P'
            Assert.That(bytes[2], Is.EqualTo(0x4E)); // 'N'
            Assert.That(bytes[3], Is.EqualTo(0x47)); // 'G'
        }

        // Equipment JSON, SVG & PNG
        using (var eqJsonReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/equipment/{ladderId}/qr", "alice"))
        using (var eqJsonResp = await host.Client.SendAsync(eqJsonReq))
        {
            Assert.That(eqJsonResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var eqResult = await eqJsonResp.Content.ReadFromJsonAsync<GateQrTokenResult>();
            Assert.That(eqResult!.SubjectScope, Is.EqualTo(RuleSubjectScope.Equipment));
        }

        using (var eqSvgReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/equipment/{ladderId}/qr.svg", "contractor1"))
        using (var eqSvgResp = await host.Client.SendAsync(eqSvgReq))
        {
            Assert.That(eqSvgResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(eqSvgResp.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/svg+xml"));
            Assert.That(await eqSvgResp.Content.ReadAsStringAsync(), Does.Contain("<svg"));
        }

        using (var eqPngReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/equipment/{ladderId}/qr.png", "contractor1"))
        using (var eqPngResp = await host.Client.SendAsync(eqPngReq))
        {
            Assert.That(eqPngResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(eqPngResp.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/png"));
            var bytes = await eqPngResp.Content.ReadAsByteArrayAsync();
            Assert.That(bytes[..4], Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        }

        // Non-owning contractor (solo1 = solo-mendez) accessing apex worker/equipment -> 403 Forbidden
        using (var crossOrgWorkerReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{juanId}/qr", "solo1"))
        using (var crossOrgWorkerResp = await host.Client.SendAsync(crossOrgWorkerReq))
        {
            Assert.That(crossOrgWorkerResp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        using (var crossOrgEquipReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/equipment/{ladderId}/qr.svg", "solo1"))
        using (var crossOrgEquipResp = await host.Client.SendAsync(crossOrgEquipReq))
        {
            Assert.That(crossOrgEquipResp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        // Cross-tenant admin -> 403 Forbidden
        using (var crossTenantReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{juanId}/qr", "beta-admin"))
        using (var crossTenantResp = await host.Client.SendAsync(crossTenantReq))
        {
            Assert.That(crossTenantResp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        // Unknown ID -> 404 Not Found
        using (var notFoundReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{Guid.NewGuid()}/qr", "alice"))
        using (var notFoundResp = await host.Client.SendAsync(notFoundReq))
        {
            Assert.That(notFoundResp.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }

        using (var notFoundEqReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/equipment/{Guid.NewGuid()}/qr.png", "alice"))
        using (var notFoundEqResp = await host.Client.SendAsync(notFoundEqReq))
        {
            Assert.That(notFoundEqResp.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }

        // Clearance denied (Maria has pending insurance; Solo is not allowed on plant-south) -> 409 Conflict
        using (var deniedWorkerReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{mariaId}/qr", "alice"))
        using (var deniedWorkerResp = await host.Client.SendAsync(deniedWorkerReq))
        {
            Assert.That(deniedWorkerResp.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        }

        using (var deniedSiteReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{soloId}/qr.svg?siteId=plant-south", "solo1"))
        using (var deniedSiteResp = await host.Client.SendAsync(deniedSiteReq))
        {
            Assert.That(deniedSiteResp.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        }
    }

    [Test]
    public async Task RevocationsEndpoint_EnforcesReaderAuth_AndReflectsBadgeVersionsAndSuspensions()
    {
        await using var host = await StartTestHostAsync();
        var (juanId, _, _, _) = await GetSeededIdsAsync(host);

        // Unauthenticated -> 401 Unauthorized
        using (var unauthReq = await host.Client.GetAsync($"/api/v1/tenants/{TenantId}/gate/revocations"))
        {
            Assert.That(unauthReq.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        // Contractor caller -> 403 Forbidden
        using (var contractorReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/revocations", "contractor1"))
        using (var contractorResp = await host.Client.SendAsync(contractorReq))
        {
            Assert.That(contractorResp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        // Cross-tenant caller -> 403 Forbidden
        using (var crossTenantReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/revocations", "beta-admin"))
        using (var crossTenantResp = await host.Client.SendAsync(crossTenantReq))
        {
            Assert.That(crossTenantResp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        // Suspend Juan -> bumps BadgeVersion to 2 and marks IsRevokedOrInactive = true
        var juan = await host.ReadStore.GetWorkerByIdAsync(TenantId, juanId);
        await host.Bus.SendAsync(new ChangeWorkerStatusCommand(
            juanId, TenantId, juan!.Version, SubjectStatus.Suspended, "Badge lost", HostAdminActor));

        using var req = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/revocations", "gate-north");
        using var resp = await host.Client.SendAsync(req);
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var payload = await resp.Content.ReadFromJsonAsync<GateRevocationsResponse>();
        Assert.That(payload, Is.Not.Null);
        Assert.That(payload!.AllSubjects.Count, Is.GreaterThanOrEqualTo(4));

        var juanStatus = payload.RevokedOrInactive.Single(s => s.SubjectId == juanId.ToString());
        Assert.That(juanStatus.BadgeVersion, Is.EqualTo(2));
        Assert.That(juanStatus.SubjectStatus, Is.EqualTo("Suspended"));
        Assert.That(juanStatus.IsRevokedOrInactive, Is.True);
    }

    [Test]
    public async Task OnlineScan_OfflineSync_GateLogs_AndMusterEndpoints_WorkEndToEndWithChainIntegrity()
    {
        await using var host = await StartTestHostAsync();
        var (juanId, _, _, ladderId) = await GetSeededIdsAsync(host);

        // Give Juan a photo storage key via a fresh worker to verify PhotoStorageKey propagation on scan & muster
        var workerWithPhotoId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await host.Bus.SendAsync(new RegisterWorkerCommand(
            workerWithPhotoId, TenantId, "apex-contractors", "Elena Vance", "ID-77889900",
            ["base-entry"], $"tenants/{TenantId}/evidence/elena-photo.jpg", ContractorApexActor));

        var govCredId = Guid.NewGuid();
        await host.Bus.SendAsync(new SubmitCredentialCommand(
            govCredId, TenantId, "apex-contractors", RuleSubjectScope.Worker, workerWithPhotoId.ToString(),
            "GOV-ID-CHECK", $"tenants/{TenantId}/evidence/elena-id.pdf", new string('a', 64),
            "elena-id.pdf", "application/pdf", "ID-77889900", now.AddDays(-2), null, ContractorApexActor));
        await host.Bus.SendAsync(new ApproveCredentialCommand(
            govCredId, TenantId, 0, null, "OK", ReviewerActor));

        // Issue worker & equipment QR tokens
        string workerToken;
        using (var wReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{workerWithPhotoId}/qr", "alice"))
        using (var wResp = await host.Client.SendAsync(wReq))
        {
            Assert.That(wResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            workerToken = (await wResp.Content.ReadFromJsonAsync<GateQrTokenResult>())!.Token;
        }

        string ladderToken;
        using (var eqReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/equipment/{ladderId}/qr", "alice"))
        using (var eqResp = await host.Client.SendAsync(eqReq))
        {
            Assert.That(eqResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            ladderToken = (await eqResp.Content.ReadFromJsonAsync<GateQrTokenResult>())!.Token;
        }

        // Contractor cannot post a gate scan -> 403
        using (var forbiddenScan = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scan", "contractor1"))
        {
            forbiddenScan.Content = JsonContent.Create(new GateScanRequest(workerToken, "plant-north", "gate-a"));
            using var resp = await host.Client.SendAsync(forbiddenScan);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        // Site-scoped gate controller (gate-north) cannot scan at plant-south -> 403
        using (var wrongSiteScan = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scan", "gate-north"))
        {
            wrongSiteScan.Content = JsonContent.Create(new GateScanRequest(workerToken, "plant-south", "gate-s1"));
            using var resp = await host.Client.SendAsync(wrongSiteScan);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        // Empty gate/site in scan request -> 400 Bad Request
        using (var badScanReq = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scan", "gate-north"))
        {
            badScanReq.Content = JsonContent.Create(new GateScanRequest(workerToken, "plant-north", ""));
            using var resp = await host.Client.SendAsync(badScanReq);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        // 1. Online Entry scan for worker -> 200 GRANTED with photo/label
        using (var entryScanReq = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scan", "gate-north"))
        {
            entryScanReq.Content = JsonContent.Create(new GateScanRequest(workerToken, "plant-north", "gate-n1", GateDirection.Entry));
            using var resp = await host.Client.SendAsync(entryScanReq);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var scan = await resp.Content.ReadFromJsonAsync<GateScanResponse>();
            Assert.That(scan, Is.Not.Null);
            Assert.That(scan!.Outcome, Is.EqualTo("GRANTED"));
            Assert.That(scan.IsGranted, Is.True);
            Assert.That(scan.SubjectLabel, Is.EqualTo("Elena Vance"));
            Assert.That(scan.PhotoStorageKey, Is.EqualTo($"tenants/{TenantId}/evidence/elena-photo.jpg"));
            Assert.That(scan.Deficiencies, Is.Empty);
        }

        // 2. Online Entry scan for Ladder #L-42 -> 200 GRANTED with ExpiringSoon warning
        using (var eqEntryReq = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scan", "gate-north"))
        {
            eqEntryReq.Content = JsonContent.Create(new GateScanRequest(ladderToken, "plant-north", "gate-n1", GateDirection.Entry));
            using var resp = await host.Client.SendAsync(eqEntryReq);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var scan = await resp.Content.ReadFromJsonAsync<GateScanResponse>();
            Assert.That(scan!.Outcome, Is.EqualTo("GRANTED"));
            Assert.That(scan.Warnings, Is.Not.Empty);
        }

        // 3. Tampered QR scan -> 200 DENIED with deficiency
        var parts = workerToken.Split('.');
        var tamperedToken = $"{parts[0]}.{parts[1]}.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        using (var badScanReq = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scan", "gate-north"))
        {
            badScanReq.Content = JsonContent.Create(new GateScanRequest(tamperedToken, "plant-north", "gate-n1", GateDirection.Entry));
            using var resp = await host.Client.SendAsync(badScanReq);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var scan = await resp.Content.ReadFromJsonAsync<GateScanResponse>();
            Assert.That(scan!.Outcome, Is.EqualTo("DENIED"));
            Assert.That(scan.IsGranted, Is.False);
            Assert.That(scan.Deficiencies, Is.Not.Empty);
        }

        // Verify Muster shows Elena + Ladder on site at plant-north
        using (var musterReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/muster?siteId=plant-north", "carol"))
        using (var musterResp = await host.Client.SendAsync(musterReq))
        {
            Assert.That(musterResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var muster = await musterResp.Content.ReadFromJsonAsync<MusterListResponse>();
            Assert.That(muster!.TotalOnSite, Is.EqualTo(2));
            Assert.That(muster.WorkersOnSite, Is.EqualTo(1));
            Assert.That(muster.EquipmentOnSite, Is.EqualTo(1));
        }

        // 4. Online Exit scan for Elena -> Muster drops to 1 (Equipment only)
        using (var exitReq = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scan", "gate-north"))
        {
            exitReq.Content = JsonContent.Create(new GateScanRequest(workerToken, "plant-north", "gate-n2", GateDirection.Exit));
            using var resp = await host.Client.SendAsync(exitReq);
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var scan = await resp.Content.ReadFromJsonAsync<GateScanResponse>();
            Assert.That(scan!.Direction, Is.EqualTo(GateDirection.Exit));
            Assert.That(scan.Outcome, Is.EqualTo("GRANTED"));
        }

        using (var musterAfterExitReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/muster?siteId=plant-north", "alice"))
        using (var musterAfterExitResp = await host.Client.SendAsync(musterAfterExitReq))
        {
            Assert.That(musterAfterExitResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var muster = await musterAfterExitResp.Content.ReadFromJsonAsync<MusterListResponse>();
            Assert.That(muster!.TotalOnSite, Is.EqualTo(1));
            Assert.That(muster.WorkersOnSite, Is.EqualTo(0));
            Assert.That(muster.EquipmentOnSite, Is.EqualTo(1));
        }

        // 5. Offline Sync: issue Juan token, then suspend Juan (BadgeVersion -> 2), then sync offline GRANTED scan
        string juanToken;
        using (var jReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/workers/{juanId}/qr", "alice"))
        using (var jResp = await host.Client.SendAsync(jReq))
        {
            juanToken = (await jResp.Content.ReadFromJsonAsync<GateQrTokenResult>())!.Token;
        }

        var juan = await host.ReadStore.GetWorkerByIdAsync(TenantId, juanId);
        await host.Bus.SendAsync(new ChangeWorkerStatusCommand(
            juanId, TenantId, juan!.Version, SubjectStatus.Suspended, "Revoked after offline scan", HostAdminActor));

        var offlineScan1 = Guid.NewGuid();
        var offlineScan2 = Guid.NewGuid();
        var syncBody = new OfflineScanSyncRequest(
        [
            new OfflineScanItem(offlineScan1, juanToken, "plant-north", "gate-off-1", GateDirection.Entry, now.AddMinutes(-15), "GRANTED"),
            new OfflineScanItem(offlineScan2, workerToken, "plant-north", "gate-off-1", GateDirection.Entry, now.AddMinutes(-10), "GRANTED")
        ]);

        using (var syncReq = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scans/sync", "gate-north"))
        {
            syncReq.Content = JsonContent.Create(syncBody);
            using var syncResp = await host.Client.SendAsync(syncReq);
            Assert.That(syncResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var synced = await syncResp.Content.ReadFromJsonAsync<OfflineScanSyncResponse>();
            Assert.That(synced!.SyncedCount, Is.EqualTo(2));
            Assert.That(synced.DuplicateCount, Is.EqualTo(0));
            Assert.That(synced.DiscrepancyCount, Is.EqualTo(1));
            Assert.That(synced.Results.Single(r => r.ScanId == offlineScan1).HasDiscrepancy, Is.True);
            Assert.That(synced.Results.Single(r => r.ScanId == offlineScan2).HasDiscrepancy, Is.False);
        }

        // Duplicate sync submission -> idempotent
        using (var dupReq = await CreateAuthedRequestAsync(host, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/gate/scans/sync", "gate-north"))
        {
            dupReq.Content = JsonContent.Create(syncBody);
            using var dupResp = await host.Client.SendAsync(dupReq);
            Assert.That(dupResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var dupResult = await dupResp.Content.ReadFromJsonAsync<OfflineScanSyncResponse>();
            Assert.That(dupResult!.SyncedCount, Is.EqualTo(0));
            Assert.That(dupResult.DuplicateCount, Is.EqualTo(2));
            Assert.That(dupResult.Results.All(r => r.SyncStatus == "Duplicate"), Is.True);
        }

        // Contractor cannot read gate logs or muster -> 403
        using (var logsForbiddenReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/logs", "contractor1"))
        using (var logsForbiddenResp = await host.Client.SendAsync(logsForbiddenReq))
        {
            Assert.That(logsForbiddenResp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        using (var musterForbiddenReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/muster", "contractor1"))
        using (var musterForbiddenResp = await host.Client.SendAsync(musterForbiddenReq))
        {
            Assert.That(musterForbiddenResp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        // Host reader reads gate logs with SHA-256 chain integrity verified
        using (var logsReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/logs?siteId=plant-north&limit=50", "carol"))
        using (var logsResp = await host.Client.SendAsync(logsReq))
        {
            Assert.That(logsResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var logs = await logsResp.Content.ReadFromJsonAsync<GateLogsResponse>();
            Assert.That(logs, Is.Not.Null);
            Assert.That(logs!.ChainIntegrityValid, Is.True);
            Assert.That(logs.CompromisedGateEvents, Is.Empty);
            Assert.That(logs.TotalLogsReturned, Is.EqualTo(6));
        }

        // Verify query filtering on logs and muster (direction, subjectScope, subjectId, limit clamping)
        using (var filteredLogsReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/logs?siteId=plant-north&direction=Exit&subjectScope=Worker&subjectId={workerWithPhotoId}&limit=5000", "carol"))
        using (var filteredLogsResp = await host.Client.SendAsync(filteredLogsReq))
        {
            Assert.That(filteredLogsResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var filteredLogs = await filteredLogsResp.Content.ReadFromJsonAsync<GateLogsResponse>();
            Assert.That(filteredLogs!.TotalLogsReturned, Is.EqualTo(1));
            Assert.That(filteredLogs.Logs[0].Direction, Is.EqualTo(GateDirection.Exit));
            Assert.That(filteredLogs.ChainIntegrityValid, Is.True);
        }

        using (var eqMusterReq = await CreateAuthedRequestAsync(host, HttpMethod.Get, $"/api/v1/tenants/{TenantId}/gate/muster?siteId=plant-north&subjectScope=Equipment", "gate-north"))
        using (var eqMusterResp = await host.Client.SendAsync(eqMusterReq))
        {
            Assert.That(eqMusterResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var eqMuster = await eqMusterResp.Content.ReadFromJsonAsync<MusterListResponse>();
            Assert.That(eqMuster!.EquipmentOnSite, Is.EqualTo(1));
            Assert.That(eqMuster.WorkersOnSite, Is.EqualTo(0));
            Assert.That(eqMuster.TotalOnSite, Is.EqualTo(1));
        }
    }
}
