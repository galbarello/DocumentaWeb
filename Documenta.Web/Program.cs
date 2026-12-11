using Documenta.Domain.Documents;
using Documenta.Domain.ReadModels;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Components;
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
builder.Services.AddSingleton<DocumentCommandHandlers>();
builder.Services.AddSingleton<DocumentTimeTravelService>();
builder.Services.AddSingleton<SampleDataSeeder>();
builder.Services.AddHostedService<DocumentProjectionInitializer>();

var app = builder.Build();

// Wire CQRS command handlers onto the bus
app.Services.GetRequiredService<DocumentCommandHandlers>().RegisterOn(bus);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseAntiforgery();
app.MapStaticAssets();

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
