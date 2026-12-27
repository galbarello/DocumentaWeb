using Documenta.Domain.GatePass;

namespace Documenta.Web;

internal static class LatamL2ServiceExtensions
{
    private static readonly string[] RegistryCountries = ["AR", "CL", "MX", "CO", "PE"];

    public static void AddLatamL2Services(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<WhatsAppContactDirectory>();
        if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("MongoDb")))
        {
            builder.Services.AddSingleton<IWhatsAppContactStore>(sp => new MongoWhatsAppContactStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<IWhatsAppMessageDeduper>(sp => new MongoWhatsAppMessageDeduper(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<IWhatsAppSessionStore>(sp => new MongoWhatsAppSessionStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<IEmergencyWaiverRequestStore>(sp => new MongoEmergencyWaiverRequestStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<ITenantPrivacyPolicyStore>(sp => new MongoTenantPrivacyPolicyStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<IPackageCatalogStore>(sp => new MongoPackageCatalogStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<ITenantEntitlementStore>(sp => new MongoTenantEntitlementStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<ITenantUsageMeter>(sp => new MongoTenantUsageMeter(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<IProjectionEpochStore>(sp => new MongoProjectionEpochStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<ISubjectPiiKeyStore>(sp => new MongoSubjectPiiKeyStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<IConsentRecordStore>(sp => new MongoConsentRecordStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<ITenantRetentionPolicyStore>(sp => new MongoTenantRetentionPolicyStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
            builder.Services.AddSingleton<ISavedReportStore>(sp => new MongoSavedReportStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
        }
        else
        {
            builder.Services.AddSingleton<IWhatsAppContactStore, InMemoryWhatsAppContactStore>();
            builder.Services.AddSingleton<IWhatsAppMessageDeduper, InMemoryWhatsAppMessageDeduper>();
            builder.Services.AddSingleton<IWhatsAppSessionStore, InMemoryWhatsAppSessionStore>();
            builder.Services.AddSingleton<IEmergencyWaiverRequestStore, InMemoryEmergencyWaiverRequestStore>();
            builder.Services.AddSingleton<ITenantPrivacyPolicyStore, InMemoryTenantPrivacyPolicyStore>();
            builder.Services.AddSingleton<IPackageCatalogStore, InMemoryPackageCatalogStore>();
            builder.Services.AddSingleton<ITenantEntitlementStore, InMemoryTenantEntitlementStore>();
            builder.Services.AddSingleton<ITenantUsageMeter, InMemoryTenantUsageMeter>();
            builder.Services.AddSingleton<IProjectionEpochStore, InMemoryProjectionEpochStore>();
            builder.Services.AddSingleton<ISubjectPiiKeyStore, InMemorySubjectPiiKeyStore>();
            builder.Services.AddSingleton<IConsentRecordStore, InMemoryConsentRecordStore>();
            builder.Services.AddSingleton<ITenantRetentionPolicyStore, InMemoryTenantRetentionPolicyStore>();
            builder.Services.AddSingleton<ISavedReportStore, InMemorySavedReportStore>();
        }

        builder.Services.AddSingleton<IEntitlementEvaluator>(sp => new EntitlementEvaluator(
            sp.GetRequiredService<IPackageCatalogStore>(),
            sp.GetRequiredService<ITenantEntitlementStore>(),
            sp.GetRequiredService<ITenantUsageMeter>(),
            sp.GetRequiredService<IConfiguration>()["Entitlements:DefaultPlanSku"] ?? DefaultPackageCatalog.GrowthSku));

        builder.Services.AddSingleton<TenantGovernanceAuditRecorder>();
        builder.Services.AddSingleton<EmergencyWaiverEscalationService>();

        builder.Services.AddHttpClient("DocumentaWhatsAppMedia")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddSingleton<WhatsAppIngestQueue>();
        builder.Services.AddSingleton(sp => new WhatsAppRateLimiter(
            sp.GetRequiredService<IConfiguration>().GetValue("WhatsApp:MaxMediaPerHour", 10)));
        builder.Services.AddSingleton<IMalwareScanner>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var opts = new Security.ClamAvScannerOptions();
            cfg.GetSection(Security.ClamAvScannerOptions.SectionName).Bind(opts);
            if (string.IsNullOrWhiteSpace(opts.Host))
            {
                return new NoOpMalwareScanner();
            }

            return new Security.ClamAvMalwareScanner(
                opts,
                sp.GetRequiredService<ILogger<Security.ClamAvMalwareScanner>>());
        });
        builder.Services.AddSingleton<IWhatsAppMediaSource>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var token = cfg["WhatsApp:AccessToken"];
            return string.IsNullOrWhiteSpace(token)
                ? new UnavailableMediaSource()
                : new WhatsAppMediaDownloader(
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient("DocumentaWhatsAppMedia"),
                    token,
                    sp.GetRequiredService<Documenta.Infrastructure.Storage.Blobs.BlobStorageOptions>().MaxFileSizeBytes,
                    cfg.GetSection("WhatsApp:MediaHostSuffixes").Get<string[]>());
        });
        builder.Services.AddSingleton<WhatsAppConversationEngine>();
        builder.Services.AddSingleton<WhatsAppNotificationBridge>();
        builder.Services.AddSingleton<WhatsAppIngestService>();
        builder.Services.AddHostedService<WhatsAppIngestWorker>();

        builder.Services.AddSingleton<IEnumerable<IGovernmentRegistryValidator>>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var list = new List<IGovernmentRegistryValidator>();
            foreach (var cc in RegistryCountries)
            {
                var endpoint = cfg[$"Registry:{cc}:Endpoint"];
                list.Add(string.IsNullOrWhiteSpace(endpoint)
                    ? new OfflineRegistryValidator(cc)
                    : new HttpRegistryValidator(cc, endpoint, cfg[$"Registry:{cc}:ApiKey"], factory.CreateClient("DocumentaRegistry")));
            }

            return list;
        });
        builder.Services.AddSingleton<GovernmentRegistryService>();

        builder.Services.AddSingleton<IWhatsAppSender>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var phoneId = cfg["WhatsApp:PhoneNumberId"];
            var token = cfg["WhatsApp:AccessToken"];
            return !string.IsNullOrWhiteSpace(phoneId) && !string.IsNullOrWhiteSpace(token)
                ? new CloudApiWhatsAppSender(sp.GetRequiredService<IHttpClientFactory>().CreateClient("DocumentaWhatsApp"), phoneId, token)
                : new LoggingWhatsAppSender(sp.GetRequiredService<ILogger<LoggingWhatsAppSender>>());
        });
    }
}
