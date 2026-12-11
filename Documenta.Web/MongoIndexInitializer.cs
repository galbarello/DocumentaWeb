using Documenta.Infrastructure.Storage;

namespace Documenta.Web;

internal sealed class MongoIndexInitializer(MongoStore store, ILogger<MongoIndexInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Ensuring MongoDB event store indexes exist...");
        await store.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("MongoDB event store indexes are ready.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
