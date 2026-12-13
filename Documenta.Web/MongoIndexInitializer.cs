using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Coordination;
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
        logger.LogInformation("Ensuring MongoDB event store and read model indexes exist...");
        await store.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);

        if (services.GetService<MongoRefreshTokenStore>() is { } tokenStore)
        {
            await tokenStore.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (services.GetService<MongoGatePassReadStore>() is { } gatePassReadStore)
        {
            await gatePassReadStore.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (services.GetService<MongoTenantSigningKeyStore>() is { } signingKeyStore)
        {
            await signingKeyStore.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (services.GetService<MongoExpiryAlertStore>() is { } expiryAlertStore)
        {
            await expiryAlertStore.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (services.GetService<MongoTenantDirectory>() is { } tenantDirectory)
        {
            await tenantDirectory.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
            var authOptions = services.GetRequiredService<AuthOptions>();
            await tenantDirectory.SeedFromOptionsIfEmptyAsync(authOptions, cancellationToken).ConfigureAwait(false);
        }

        if (services.GetService<MongoWebhookStore>() is { } webhookStore)
        {
            await webhookStore.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (services.GetService<MongoDocumentPreVerificationStore>() is { } preVerificationStore)
        {
            await preVerificationStore.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (services.GetService<MongoTenantAiConfigStore>() is { } aiConfigStore)
        {
            await aiConfigStore.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (services.GetService<MongoDistributedLeaseProvider>() is { } leaseProvider)
        {
            await leaseProvider.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        logger.LogInformation("MongoDB indexes are ready.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
