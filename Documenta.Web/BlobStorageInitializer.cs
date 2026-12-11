using Documenta.Infrastructure.Storage.Blobs;

namespace Documenta.Web;

internal sealed class BlobStorageInitializer(IBlobStorage blobStorage, ILogger<BlobStorageInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Ensuring compliance evidence blob bucket exists...");
        await blobStorage.EnsureBucketAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Compliance evidence blob storage is ready.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
