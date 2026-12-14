using Documenta.Domain.GatePass;

namespace Documenta.Web;

internal static class LatamL2ServiceExtensions
{
    private static readonly string[] RegistryCountries = ["AR", "CL"];

    public static void AddLatamL2Services(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<WhatsAppContactDirectory>();
        if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("MongoDb")))
        {
            builder.Services.AddSingleton<IWhatsAppContactStore>(sp => new MongoWhatsAppContactStore(sp.GetRequiredService<MongoDB.Driver.IMongoDatabase>()));
        }
        else
        {
            builder.Services.AddSingleton<IWhatsAppContactStore, InMemoryWhatsAppContactStore>();
        }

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
