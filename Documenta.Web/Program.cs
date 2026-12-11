using Documenta.Domain.Documents;
using Documenta.Domain.ReadModels;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Auth;
using Documenta.Web.Components;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;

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

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var authOptions = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton<UserDirectory>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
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
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<ICurrentActorService, BlazorCurrentActorService>();

var bus = new InMemoryBus();
builder.Services.AddSingleton(bus);
builder.Services.AddSingleton<IBus>(bus);
builder.Services.AddSingleton<IPublisher>(bus);
builder.Services.AddSingleton<ISender>(bus);

var mongoConnectionString = builder.Configuration.GetConnectionString("MongoDb");
var usesMongo = !string.IsNullOrWhiteSpace(mongoConnectionString);
builder.Services.AddSingleton(new StorageRuntimeInfo(usesMongo ? "MongoDB" : "InMemory", usesMongo));

if (usesMongo)
{
    var databaseName = builder.Configuration["MongoDb:DatabaseName"] ?? "documenta";
    builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(mongoConnectionString));
    builder.Services.AddSingleton(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(databaseName));
    builder.Services.AddSingleton(sp =>
        new MongoStore(sp.GetRequiredService<IMongoDatabase>(), sp.GetRequiredService<IPublisher>()));
    builder.Services.AddSingleton<IEventStore>(sp => sp.GetRequiredService<MongoStore>());
    builder.Services.AddHostedService<MongoIndexInitializer>();
}
else
{
    builder.Services.AddSingleton<IEventStore>(sp =>
        new InMemoryEventStore(sp.GetRequiredService<IPublisher>()));
}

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
builder.Services.AddSingleton<SampleDataSeeder>();
builder.Services.AddHostedService<DocumentProjectionInitializer>();

var app = builder.Build();

// Wire CQRS command handlers onto the bus
app.Services.GetRequiredService<DocumentCommandHandlers>().RegisterOn(bus);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();

// Auth endpoints (cookie sign-in / demo switch / sign-out)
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
    var actor = directory.Authenticate(username, password);
    if (actor is null)
    {
        return Results.Redirect($"/login?error=invalid&returnUrl={Uri.EscapeDataString(SanitizeReturnUrl(returnUrl))}");
    }

    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        UserDirectory.CreatePrincipal(actor));

    return Results.Redirect(SanitizeReturnUrl(returnUrl));
});

app.MapPost("/auth/demo-login", async (
    HttpContext httpContext,
    UserDirectory directory,
    [FromForm] string username,
    [FromForm] string? returnUrl) =>
{
    var actor = directory.FindDemoActor(username);
    if (actor is null)
    {
        return Results.Redirect("/login?error=invalid");
    }

    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        UserDirectory.CreatePrincipal(actor));

    return Results.Redirect(SanitizeReturnUrl(returnUrl));
});

app.MapPost("/auth/logout", async (HttpContext httpContext) =>
{
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
});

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
