using System.IO.Compression;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Coordination;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Documenta.Web.Exports;
using Documenta.Web.Localization;
using Documenta.Web.Notifications;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.ResponseCompression;
using MongoDB.Driver;
using MongoDB.Driver.Core.Extensions.DiagnosticSources;

namespace Documenta.Web;

internal static class ServiceCollectionExtensions
{
    public const string ApiAuthSchemes =
        $"{JwtBearerDefaults.AuthenticationScheme},{CookieAuthenticationDefaults.AuthenticationScheme}";

    public static (InMemoryBus Bus, AuthOptions AuthOptions, BlobStorageOptions BlobOptions, bool UsesMongo)
        AddDocumentaServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddRazorComponents().AddInteractiveServerComponents(options =>
        {
            options.DisconnectedCircuitMaxRetained = 32;
            options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(1);
            options.MaxBufferedUnacknowledgedRenderBatches = 10;
        });
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });
        builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.AddOpenApi();
        builder.Services.AddHttpClient("DocumentaWebhooks");
        builder.Services.AddHttpClient("DocumentaAi");
        builder.Services.AddHttpClient("DocumentaRegistry");
        builder.Services.AddHttpClient("DocumentaWhatsApp");
        builder.AddLatamL2Services();
        builder.Services.AddScoped<IUiLocalizer, UiLocalizer>();

        var authOptions = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
        var jwtSigningKeyBytes = authOptions.Jwt.ResolveSigningKeyBytes(allowEphemeralFallback: builder.Environment.IsDevelopment());

        builder.Services.AddSingleton(authOptions);
        builder.Services.AddSingleton(authOptions.Jwt);
        builder.Services.AddSingleton<InvitationService>();
        builder.Services.AddSingleton<UserDirectory>();

        var bus = new InMemoryBus();
        builder.Services.AddSingleton(bus);
        builder.Services.AddSingleton<IBus>(bus);
        builder.Services.AddSingleton<IPublisher>(bus);
        builder.Services.AddSingleton<ISender>(bus);

        var (usesMongo, blobOptions) = AddStorageAndBlobs(builder, authOptions);
        AddAuthenticationAndAuthorization(builder, authOptions, jwtSigningKeyBytes);
        AddDomainAndAiServices(builder, bus, jwtSigningKeyBytes);

        return (bus, authOptions, blobOptions, usesMongo);
    }

    private static (bool UsesMongo, BlobStorageOptions BlobOptions) AddStorageAndBlobs(
        WebApplicationBuilder builder,
        AuthOptions authOptions)
    {
        var mongoConnectionString = builder.Configuration.GetConnectionString("MongoDb");
        var usesMongo = !string.IsNullOrWhiteSpace(mongoConnectionString);
        builder.Services.AddSingleton(new StorageRuntimeInfo(usesMongo ? "MongoDB" : "InMemory", usesMongo));

        if (usesMongo)
        {
            RegisterMongoStores(builder.Services, mongoConnectionString!, builder.Configuration["MongoDb:DatabaseName"] ?? "documenta");
        }
        else
        {
            RegisterInMemoryStores(builder.Services, authOptions);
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

        return (usesMongo, blobOptions);
    }

    private static void RegisterMongoStores(IServiceCollection services, string connectionString, string databaseName)
    {
        services.AddSingleton<IMongoClient>(_ =>
        {
            var settings = MongoClientSettings.FromConnectionString(connectionString);
            settings.MaxConnectionPoolSize = 150;
            settings.MinConnectionPoolSize = 8;
            settings.MaxConnecting = 16;
            settings.WaitQueueTimeout = TimeSpan.FromSeconds(15);
            settings.ClusterConfigurator = cb => cb.Subscribe(new DiagnosticsActivityEventSubscriber());
            return new MongoClient(settings);
        });
        services.AddSingleton(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(databaseName));
        services.AddSingleton(sp => new MongoStore(sp.GetRequiredService<IMongoDatabase>(), sp.GetRequiredService<IPublisher>()));
        services.AddSingleton<IEventStore>(sp => sp.GetRequiredService<MongoStore>());
        services.AddSingleton(sp => new MongoRefreshTokenStore(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IRefreshTokenStore>(sp => sp.GetRequiredService<MongoRefreshTokenStore>());
        services.AddMemoryCache();
        services.AddSingleton(sp => new MongoGatePassReadStore(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IGatePassReadStore>(sp => new CachedGatePassReadStore(
            sp.GetRequiredService<MongoGatePassReadStore>(),
            sp.GetRequiredService<IProjectionEpochStore>(),
            sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>()));
        services.AddSingleton(sp => new MongoTenantSigningKeyStore(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<ITenantSigningKeyStore>(sp => sp.GetRequiredService<MongoTenantSigningKeyStore>());
        services.AddSingleton(sp => new MongoExpiryAlertStore(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IExpiryAlertStore>(sp => sp.GetRequiredService<MongoExpiryAlertStore>());
        services.AddSingleton(sp => new MongoTenantDirectory(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<ITenantDirectory>(sp => sp.GetRequiredService<MongoTenantDirectory>());
        services.AddSingleton(sp => new MongoWebhookStore(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IWebhookStore>(sp => sp.GetRequiredService<MongoWebhookStore>());
        services.AddSingleton(sp => new MongoDocumentPreVerificationStore(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IDocumentPreVerificationStore>(sp => sp.GetRequiredService<MongoDocumentPreVerificationStore>());
        services.AddSingleton(sp => new MongoTenantAiConfigStore(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<ITenantAiConfigStore>(sp => sp.GetRequiredService<MongoTenantAiConfigStore>());
        services.AddSingleton(sp => new MongoDistributedLeaseProvider(sp.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IDistributedLeaseProvider>(sp => sp.GetRequiredService<MongoDistributedLeaseProvider>());
        services.AddHostedService<MongoIndexInitializer>();
    }

    private static void RegisterInMemoryStores(IServiceCollection services, AuthOptions authOptions)
    {
        services.AddSingleton<IEventStore>(sp => new InMemoryEventStore(sp.GetRequiredService<IPublisher>()));
        services.AddSingleton<IRefreshTokenStore, InMemoryRefreshTokenStore>();
        services.AddMemoryCache();
        services.AddSingleton<InMemoryGatePassReadStore>();
        services.AddSingleton<IGatePassReadStore>(sp => new CachedGatePassReadStore(
            sp.GetRequiredService<InMemoryGatePassReadStore>(),
            sp.GetRequiredService<IProjectionEpochStore>(),
            sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>()));
        services.AddSingleton<ITenantSigningKeyStore, InMemoryTenantSigningKeyStore>();
        services.AddSingleton<IExpiryAlertStore, InMemoryExpiryAlertStore>();
        services.AddSingleton<ITenantDirectory>(_ => new InMemoryTenantDirectory(authOptions));
        services.AddSingleton<IWebhookStore, InMemoryWebhookStore>();
        services.AddSingleton<IDocumentPreVerificationStore, InMemoryDocumentPreVerificationStore>();
        services.AddSingleton<ITenantAiConfigStore, InMemoryTenantAiConfigStore>();
        services.AddSingleton<IDistributedLeaseProvider, InMemoryDistributedLeaseProvider>();
    }

    private static void AddAuthenticationAndAuthorization(
        WebApplicationBuilder builder,
        AuthOptions authOptions,
        byte[] jwtSigningKeyBytes)
    {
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
                options.Events.OnRedirectToLogin = ctx => HandleApiOrRedirect(ctx, StatusCodes.Status401Unauthorized);
                options.Events.OnRedirectToAccessDenied = ctx => HandleApiOrRedirect(ctx, StatusCodes.Status403Forbidden);
            })
            .AddJwtBearer(options => options.TokenValidationParameters = jwtValidationParams);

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
    }

    private static Task HandleApiOrRedirect(
        Microsoft.AspNetCore.Authentication.RedirectContext<CookieAuthenticationOptions> context,
        int apiStatusCode)
    {
        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = apiStatusCode;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    }

    private static void AddDomainAndAiServices(
        WebApplicationBuilder builder,
        InMemoryBus bus,
        byte[] jwtSigningKeyBytes)
    {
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
        builder.Services.AddSingleton<PaymentClearanceEvaluator>();
        builder.Services.AddSingleton<ContractorAnalyticsService>();
        builder.Services.AddSingleton<IReportSandboxService, ReportSandboxService>();
        builder.Services.AddSingleton<LatamCountryPackProvisioner>();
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
        builder.Services.AddSingleton<AiTokenOptimizer>();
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
    }
}
