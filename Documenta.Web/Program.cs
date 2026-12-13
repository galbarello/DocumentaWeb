using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Documenta.Web.Components;
using Documenta.Web.Exports;
using Documenta.Web.Localization;
using Documenta.Web.Notifications;
using Documenta.Web.Observability;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using MongoDB.Driver.Core.Extensions.DiagnosticSources;

if (args.Contains("--healthcheck", StringComparer.OrdinalIgnoreCase))
{
    var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';', ',').FirstOrDefault() ?? "8080";
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        using var response = await client.GetAsync($"http://127.0.0.1:{port}/health/live");
        return response.IsSuccessStatusCode ? 0 : 1;
    }
    catch
    {
        return 1;
    }
}

var builder = WebApplication.CreateBuilder(args);
builder.AddDocumentaObservability();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddOpenApi();
builder.Services.AddHttpClient("DocumentaWebhooks");
builder.Services.AddHttpClient("DocumentaAi");
builder.Services.AddScoped<IUiLocalizer, UiLocalizer>();

var authOptions = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
var jwtSigningKeyBytes = authOptions.Jwt.ResolveSigningKeyBytes(allowEphemeralFallback: builder.Environment.IsDevelopment());

builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton(authOptions.Jwt);
builder.Services.AddSingleton<InvitationService>();
builder.Services.AddSingleton<UserDirectory>();

var mongoConnectionString = builder.Configuration.GetConnectionString("MongoDb");
var usesMongo = !string.IsNullOrWhiteSpace(mongoConnectionString);
builder.Services.AddSingleton(new StorageRuntimeInfo(usesMongo ? "MongoDB" : "InMemory", usesMongo));

var bus = new InMemoryBus();
builder.Services.AddSingleton(bus);
builder.Services.AddSingleton<IBus>(bus);
builder.Services.AddSingleton<IPublisher>(bus);
builder.Services.AddSingleton<ISender>(bus);

if (usesMongo)
{
    var databaseName = builder.Configuration["MongoDb:DatabaseName"] ?? "documenta";
    builder.Services.AddSingleton<IMongoClient>(_ =>
    {
        var settings = MongoClientSettings.FromConnectionString(mongoConnectionString);
        settings.ClusterConfigurator = cb => cb.Subscribe(new DiagnosticsActivityEventSubscriber());
        return new MongoClient(settings);
    });
    builder.Services.AddSingleton(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(databaseName));
    builder.Services.AddSingleton(sp =>
        new MongoStore(sp.GetRequiredService<IMongoDatabase>(), sp.GetRequiredService<IPublisher>()));
    builder.Services.AddSingleton<IEventStore>(sp => sp.GetRequiredService<MongoStore>());
    builder.Services.AddSingleton(sp => new MongoRefreshTokenStore(sp.GetRequiredService<IMongoDatabase>()));
    builder.Services.AddSingleton<IRefreshTokenStore>(sp => sp.GetRequiredService<MongoRefreshTokenStore>());
    builder.Services.AddSingleton(sp => new MongoGatePassReadStore(sp.GetRequiredService<IMongoDatabase>()));
    builder.Services.AddSingleton<IGatePassReadStore>(sp => sp.GetRequiredService<MongoGatePassReadStore>());
    builder.Services.AddSingleton(sp => new MongoTenantSigningKeyStore(sp.GetRequiredService<IMongoDatabase>()));
    builder.Services.AddSingleton<ITenantSigningKeyStore>(sp => sp.GetRequiredService<MongoTenantSigningKeyStore>());
    builder.Services.AddSingleton(sp => new MongoExpiryAlertStore(sp.GetRequiredService<IMongoDatabase>()));
    builder.Services.AddSingleton<IExpiryAlertStore>(sp => sp.GetRequiredService<MongoExpiryAlertStore>());
    builder.Services.AddSingleton(sp => new MongoTenantDirectory(sp.GetRequiredService<IMongoDatabase>()));
    builder.Services.AddSingleton<ITenantDirectory>(sp => sp.GetRequiredService<MongoTenantDirectory>());
    builder.Services.AddSingleton(sp => new MongoWebhookStore(sp.GetRequiredService<IMongoDatabase>()));
    builder.Services.AddSingleton<IWebhookStore>(sp => sp.GetRequiredService<MongoWebhookStore>());
    builder.Services.AddSingleton(sp => new MongoDocumentPreVerificationStore(sp.GetRequiredService<IMongoDatabase>()));
    builder.Services.AddSingleton<IDocumentPreVerificationStore>(sp => sp.GetRequiredService<MongoDocumentPreVerificationStore>());
    builder.Services.AddSingleton(sp => new MongoTenantAiConfigStore(sp.GetRequiredService<IMongoDatabase>()));
    builder.Services.AddSingleton<ITenantAiConfigStore>(sp => sp.GetRequiredService<MongoTenantAiConfigStore>());
    builder.Services.AddHostedService<MongoIndexInitializer>();
}
else
{
    builder.Services.AddSingleton<IEventStore>(sp =>
        new InMemoryEventStore(sp.GetRequiredService<IPublisher>()));
    builder.Services.AddSingleton<IRefreshTokenStore, InMemoryRefreshTokenStore>();
    builder.Services.AddSingleton<IGatePassReadStore, InMemoryGatePassReadStore>();
    builder.Services.AddSingleton<ITenantSigningKeyStore, InMemoryTenantSigningKeyStore>();
    builder.Services.AddSingleton<IExpiryAlertStore, InMemoryExpiryAlertStore>();
    builder.Services.AddSingleton<ITenantDirectory>(_ => new InMemoryTenantDirectory(authOptions));
    builder.Services.AddSingleton<IWebhookStore, InMemoryWebhookStore>();
    builder.Services.AddSingleton<IDocumentPreVerificationStore, InMemoryDocumentPreVerificationStore>();
    builder.Services.AddSingleton<ITenantAiConfigStore, InMemoryTenantAiConfigStore>();
}

var blobOptions = builder.Configuration.GetSection(BlobStorageOptions.SectionName).Get<BlobStorageOptions>() ?? new BlobStorageOptions();
builder.Services.AddSingleton(blobOptions);
if (blobOptions.UsesS3)
{
    builder.Services.AddSingleton<IBlobStorage>(_ => new S3BlobStorage(blobOptions));
    builder.Services.AddHostedService<BlobStorageInitializer>();
}
else
{
    builder.Services.AddSingleton<IBlobStorage>(_ => new InMemoryBlobStorage(blobOptions));
}

builder.Services.AddSingleton(sp => new JwtTokenService(
    authOptions.Jwt,
    jwtSigningKeyBytes,
    sp.GetRequiredService<IRefreshTokenStore>(),
    sp.GetRequiredService<UserDirectory>()));

var jwtValidationParams = new JwtTokenService(
    authOptions.Jwt,
    jwtSigningKeyBytes,
    new InMemoryRefreshTokenStore(),
    new UserDirectory(authOptions)).CreateValidationParameters();

const string ApiAuthSchemes = $"{JwtBearerDefaults.AuthenticationScheme},{CookieAuthenticationDefaults.AuthenticationScheme}";

var authBuilder = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.LogoutPath = "/auth/logout";
        options.Cookie.Name = "documenta.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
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
        options.TokenValidationParameters = jwtValidationParams;
    });

if (authOptions.Oidc.Enabled && !string.IsNullOrWhiteSpace(authOptions.Oidc.Authority))
{
    authBuilder.AddOpenIdConnect("oidc", options =>
    {
        options.Authority = authOptions.Oidc.Authority;
        options.ClientId = authOptions.Oidc.ClientId;
        options.ClientSecret = authOptions.Oidc.ClientSecret;
        options.ResponseType = "code";
        options.SaveTokens = false;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.Scope.Add("openid");
        options.Scope.Add("profile");
        options.Scope.Add("email");
        options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    });
}

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("ApiAuthenticated", policy =>
        policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, CookieAuthenticationDefaults.AuthenticationScheme)
            .RequireAuthenticatedUser());

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<ICurrentActorService, BlazorCurrentActorService>();

builder.Services.AddSingleton(typeof(IRepository<>), typeof(Repository<>));

var readStore = new InMemoryDocumentReadStore();
var projector = new DocumentReadModelProjector(readStore);
projector.RegisterOn(bus);

builder.Services.AddSingleton(readStore);
builder.Services.AddSingleton<IDocumentReadStore>(readStore);
builder.Services.AddSingleton(projector);
builder.Services.AddSingleton<DocumentTimeTravelService>();
builder.Services.AddSingleton<DocumentDiffService>();
builder.Services.AddSingleton<DocumentCommandHandlers>();
builder.Services.AddSingleton<GatePassReadModelProjector>();
builder.Services.AddSingleton<GatePassCommandHandlers>();
builder.Services.AddSingleton<ClearanceEvaluator>();
builder.Services.AddSingleton<GateQrTokenService>();
builder.Services.AddSingleton<GateCheckCommandHandlers>();
builder.Services.AddSingleton<GateCheckService>();
builder.Services.AddSingleton<GateQrRenderer>();
var notificationOptions = builder.Configuration.GetSection(NotificationOptions.SectionName).Get<NotificationOptions>() ?? new NotificationOptions();
builder.Services.AddSingleton(notificationOptions);
builder.Services.AddSingleton<INotificationDispatcher, CompositeNotificationDispatcher>();
builder.Services.AddSingleton<AuditExportService>();

var aiPreVerifyOptions = builder.Configuration.GetSection(AiPreVerificationOptions.SectionName).Get<AiPreVerificationOptions>() ?? new AiPreVerificationOptions();
builder.Services.AddSingleton(aiPreVerifyOptions);
builder.Services.AddSingleton(_ => AiSecretProtector.FromOptions(aiPreVerifyOptions, jwtSigningKeyBytes));
builder.Services.AddSingleton<TenantAiConfigService>();
builder.Services.AddSingleton<LocalHeuristicPreVerifier>();
builder.Services.AddSingleton<PluggableDocumentPreVerifier>();
builder.Services.AddSingleton<IDocumentPreVerifier>(sp => sp.GetRequiredService<PluggableDocumentPreVerifier>());
builder.Services.AddSingleton<CredentialPreVerificationCoordinator>();

var expiryAlertOptions = builder.Configuration.GetSection(ExpiryAlertOptions.SectionName).Get<ExpiryAlertOptions>() ?? new ExpiryAlertOptions();
builder.Services.AddSingleton(expiryAlertOptions);
builder.Services.AddSingleton<ExpiryAlertEvaluator>();
builder.Services.AddSingleton<SampleDataSeeder>();
builder.Services.AddSingleton<GatePassSampleSeeder>();
builder.Services.AddHostedService<DocumentProjectionInitializer>();
builder.Services.AddHostedService<ExpiryAlertBackgroundService>();

var app = builder.Build();

// Wire CQRS command handlers and projectors onto the bus
app.Services.GetRequiredService<DocumentCommandHandlers>().RegisterOn(bus);
app.Services.GetRequiredService<GatePassReadModelProjector>().RegisterOn(bus);
app.Services.GetRequiredService<GatePassCommandHandlers>().RegisterOn(bus);
app.Services.GetRequiredService<GateCheckCommandHandlers>().RegisterOn(bus);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

// Baseline HTTP security headers (preserve camera=(self) for PWA QR scanner & evidence upload)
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

app.UseDocumentaRequestCorrelation();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapOpenApi();

// Cookie Auth endpoints (Web UI)
static string SanitizeReturnUrl(string? returnUrl) =>
    !string.IsNullOrWhiteSpace(returnUrl)
    && returnUrl.StartsWith('/')
    && !returnUrl.StartsWith("//", StringComparison.Ordinal)
    && !returnUrl.StartsWith("/\\", StringComparison.Ordinal)
        ? returnUrl
        : "/";

app.MapPost("/auth/login", async (
    HttpContext httpContext,
    UserDirectory directory,
    [FromForm] string username,
    [FromForm] string password,
    [FromForm] string? returnUrl) =>
{
    var user = directory.AuthenticateFull(username, password);
    if (user is null)
    {
        return Results.Redirect($"/login?error=invalid&returnUrl={Uri.EscapeDataString(SanitizeReturnUrl(returnUrl))}");
    }

    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        UserDirectory.CreatePrincipal(user));

    return Results.Redirect(SanitizeReturnUrl(returnUrl));
});

app.MapPost("/auth/demo-login", async (
    HttpContext httpContext,
    UserDirectory directory,
    [FromForm] string username,
    [FromForm] string? returnUrl) =>
{
    var user = directory.FindDemoUser(username);
    if (user is null)
    {
        return Results.Redirect("/login?error=invalid");
    }

    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        UserDirectory.CreatePrincipal(user));

    return Results.Redirect(SanitizeReturnUrl(returnUrl));
});

app.MapPost("/auth/logout", async (HttpContext httpContext) =>
{
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
});

// Versioned REST API v1 (Mobile PWA & External Integrations)
var apiV1 = app.MapGroup("/api/v1");

apiV1.MapPost("/auth/token", async (
    TokenLoginRequest request,
    UserDirectory directory,
    JwtTokenService tokenService,
    CancellationToken ct) =>
{
    var user = directory.AuthenticateFull(request.Username, request.Password);
    if (user is null)
    {
        return Results.Unauthorized();
    }

    var pair = await tokenService.IssueTokenPairAsync(user, cancellationToken: ct);
    return Results.Ok(pair);
}).DisableAntiforgery();

apiV1.MapPost("/auth/refresh", async (
    RefreshTokenRequest request,
    JwtTokenService tokenService,
    CancellationToken ct) =>
{
    var pair = await tokenService.RefreshAsync(request.RefreshToken, ct);
    return pair is null ? Results.Unauthorized() : Results.Ok(pair);
}).DisableAntiforgery();

apiV1.MapPost("/auth/revoke", async (
    RefreshTokenRequest request,
    JwtTokenService tokenService,
    CancellationToken ct) =>
{
    await tokenService.RevokeAsync(request.RefreshToken, ct);
    return Results.NoContent();
}).DisableAntiforgery();

apiV1.MapGet("/auth/me", (HttpContext httpContext) =>
{
    var tenantActor = httpContext.User.ToTenantActorContext();
    return Results.Ok(new
    {
        tenantActor.ActorId,
        tenantActor.DisplayName,
        tenantActor.TenantId,
        tenantActor.ContractorOrgId,
        tenantActor.AssignedSiteId,
        tenantActor.AuthorizedTenantIds,
        Roles = tenantActor.Roles.Select(r => r.ToString()).ToList()
    });
}).RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = ApiAuthSchemes });

// Tenant-isolated evidence blob endpoints
apiV1.MapPost("/tenants/{tenantId}/evidence", async (
    string tenantId,
    HttpContext httpContext,
    IBlobStorage blobStorage,
    CancellationToken ct) =>
{
    var actor = httpContext.User.ToTenantActorContext();
    try
    {
        TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
        if (!actor.IsPlatformAdmin
            && !actor.HasRole(GatePassRole.HostAdmin)
            && !actor.HasRole(GatePassRole.ContractorAdmin)
            && !actor.HasRole(GatePassRole.ContractorWorker))
        {
            return Results.Json(
                new { Code = "tenant-forbidden", Error = "Insufficient role to upload compliance evidence." },
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (!httpContext.Request.HasFormContentType)
        {
            return Results.BadRequest(new { Error = "Multipart form-data with a 'file' field is required." });
        }

        var form = await httpContext.Request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
        if (file is null)
        {
            return Results.BadRequest(new { Error = "Missing 'file' upload." });
        }

        await using var stream = file.OpenReadStream();
        var stored = await blobStorage.PutEvidenceAsync(tenantId, stream, file.FileName, file.ContentType, ct);
        return Results.Ok(stored);
    }
    catch (DomainError ex) when (ex.Name == "tenant-forbidden")
    {
        return Results.Json(
            new { Code = ex.Name, Error = ex.Message },
            statusCode: StatusCodes.Status403Forbidden);
    }
    catch (DomainError ex)
    {
        return Results.BadRequest(new { Code = ex.Name, Error = ex.Message });
    }
}).RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = ApiAuthSchemes }).DisableAntiforgery();

apiV1.MapGet("/tenants/{tenantId}/evidence/{*storageKey}", async (
    string tenantId,
    string storageKey,
    HttpContext httpContext,
    IBlobStorage blobStorage,
    CancellationToken ct) =>
{
    var actor = httpContext.User.ToTenantActorContext();
    try
    {
        TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
        var blob = await blobStorage.GetAsync(tenantId, storageKey, ct);
        if (blob is null)
        {
            return Results.NotFound();
        }

        return Results.File(blob.Content, blob.ContentType, blob.FileName);
    }
    catch (DomainError ex) when (ex.Name == "tenant-forbidden")
    {
        return Results.Json(
            new { Code = ex.Name, Error = ex.Message },
            statusCode: StatusCodes.Status403Forbidden);
    }
    catch (DomainError ex)
    {
        return Results.BadRequest(new { Code = ex.Name, Error = ex.Message });
    }
}).RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = ApiAuthSchemes });

// Public JWKS endpoint for offline gate scanner key distribution
app.MapGatePassJwks();

// GatePass compliance domain REST API v1
apiV1.MapGatePassApiV1(ApiAuthSchemes);
apiV1.MapGatePassPhase3ApiV1(ApiAuthSchemes);
apiV1.MapIdentityApiV1(ApiAuthSchemes);
apiV1.MapCommercialApiV1(ApiAuthSchemes);
apiV1.MapPhase7ApiV1(ApiAuthSchemes);
apiV1.MapByoaiApiV1(ApiAuthSchemes);
app.MapOidcChallengeEndpoint(authOptions);

// Health & readiness probes
app.MapGet("/health/live", () => Results.Ok(new
{
    Status = "Healthy",
    TimestampUtc = DateTimeOffset.UtcNow
}));

async Task<IResult> CheckReadinessAsync(IServiceProvider services, CancellationToken cancellationToken)
{
    if (!usesMongo)
    {
        return Results.Ok(new
        {
            Status = "Healthy",
            Storage = "InMemory",
            BlobStorage = blobOptions.UsesS3 ? "S3" : "InMemory",
            TimestampUtc = DateTimeOffset.UtcNow
        });
    }

    try
    {
        var store = services.GetRequiredService<MongoStore>();
        await store.PingAsync(cancellationToken);
        return Results.Ok(new
        {
            Status = "Healthy",
            Storage = "MongoDB",
            BlobStorage = blobOptions.UsesS3 ? "S3" : "InMemory",
            TimestampUtc = DateTimeOffset.UtcNow
        });
    }
    catch (Exception ex)
    {
        return Results.Json(
            new
            {
                Status = "Unhealthy",
                Storage = "MongoDB",
                Error = ex.Message,
                TimestampUtc = DateTimeOffset.UtcNow
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}

app.MapGet("/health/ready", CheckReadinessAsync);
app.MapGet("/health", CheckReadinessAsync);

// Lightweight JSON API endpoints alongside Blazor UI
var api = app.MapGroup("/api");
api.MapGet("/documents", (IDocumentReadStore store) => Results.Ok(store.GetAllDocuments()));
api.MapGet("/documents/{id:guid}", (Guid id, IDocumentReadStore store) =>
    store.GetDocument(id) is { } doc ? Results.Ok(doc) : Results.NotFound());
api.MapGet("/documents/{id:guid}/events", (Guid id, IDocumentReadStore store) =>
    Results.Ok(store.GetAuditEventsForDocument(id)));
api.MapGet("/events", (IDocumentReadStore store) => Results.Ok(store.GetAllAuditEvents()));

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.RunAsync();
return 0;

public sealed record StorageRuntimeInfo(string Mode, bool UsesMongo);
public sealed record TokenLoginRequest(string Username, string Password);
public sealed record RefreshTokenRequest(string RefreshToken);
