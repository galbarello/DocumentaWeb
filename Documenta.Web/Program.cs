using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Web;
using Documenta.Web.Auth;
using Documenta.Web.Components;
using Documenta.Web.Localization;
using Documenta.Web.Observability;

if (args.Contains("--healthcheck", StringComparer.OrdinalIgnoreCase))
{
    var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';', ',').FirstOrDefault() ?? "8080";
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        using var response = await client.GetAsync($"http://127.0.0.1:{port}/health/live");
        return response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        return 1;
    }
}

var builder = WebApplication.CreateBuilder(args);
builder.AddDocumentaObservability();
var (bus, authOptions, blobOptions, usesMongo) = builder.AddDocumentaServices();

var app = builder.Build();

app.Services.GetRequiredService<DocumentCommandHandlers>().RegisterOn(bus);
app.Services.GetRequiredService<GatePassReadModelProjector>().RegisterOn(bus);
app.Services.GetRequiredService<GatePassCommandHandlers>().RegisterOn(bus);
app.Services.GetRequiredService<GateCheckCommandHandlers>().RegisterOn(bus);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseResponseCompression();
app.UseBaselineSecurityHeaders();
app.UseDocumentaRequestCorrelation();
app.Use(async (http, next) =>
{
    Documenta.Web.Localization.LocaleResolver.Current = Documenta.Web.Localization.LocaleResolver.Resolve(http);
    await next().ConfigureAwait(false);
});
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapOpenApi();

app.MapWebCookieAuthEndpoints();
app.MapLocalizationEndpoints();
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
apiV1.MapLatamApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
apiV1.MapLatamL2ApiV1(ServiceCollectionExtensions.ApiAuthSchemes);
apiV1.MapCompliancePostureEndpoints(ServiceCollectionExtensions.ApiAuthSchemes);
apiV1.MapContractorAnalyticsEndpoints(ServiceCollectionExtensions.ApiAuthSchemes);
app.MapWhatsAppWebhook();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.RunAsync();
return 0;
