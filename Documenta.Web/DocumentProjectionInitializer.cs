using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Infrastructure.Storage;

namespace Documenta.Web;

internal sealed class DocumentProjectionInitializer(
    IEventStore eventStore,
    DocumentReadModelProjector documentProjector,
    GatePassReadModelProjector gatePassProjector,
    ILogger<DocumentProjectionInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Hydrating document and GatePass read models from event store...");
        await documentProjector.RebuildFromStoreAsync(eventStore, cancellationToken).ConfigureAwait(false);
        await gatePassProjector.RebuildFromStoreAsync(eventStore, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("All read models hydrated.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
