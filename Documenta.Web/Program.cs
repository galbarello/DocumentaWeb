using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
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

var bus = new InMemoryBus();
builder.Services.AddSingleton(bus);
builder.Services.AddSingleton<IBus>(bus);
builder.Services.AddSingleton<IPublisher>(bus);
builder.Services.AddSingleton<ISender>(bus);

var mongoConnectionString = builder.Configuration.GetConnectionString("MongoDb");
var usesMongo = !string.IsNullOrWhiteSpace(mongoConnectionString);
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

builder.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new
{
    Application = "Documenta.Web",
    Status = "Running",
    Storage = usesMongo ? "MongoDB" : "InMemory"
}));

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

await app.RunAsync();
return 0;
