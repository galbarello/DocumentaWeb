using Documenta.Domain.ReadModels;
using Documenta.Infrastructure.Storage;

namespace Documenta.Web;

internal sealed class DocumentProjectionInitializer(
    IEventStore eventStore,
    DocumentReadModelProjector projector,
    ILogger<DocumentProjectionInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Hydrating document read models from event store...");
        await projector.RebuildFromStoreAsync(eventStore, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Document read models hydrated.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
