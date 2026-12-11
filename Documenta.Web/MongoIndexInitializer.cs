using Documenta.Infrastructure.Storage;
using Documenta.Web.Auth;

namespace Documenta.Web;

internal sealed class MongoIndexInitializer(
    MongoStore store,
    IServiceProvider services,
    ILogger<MongoIndexInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Ensuring MongoDB event store indexes exist...");
        await store.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);

        if (services.GetService<MongoRefreshTokenStore>() is { } tokenStore)
        {
            await tokenStore.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        logger.LogInformation("MongoDB indexes are ready.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
