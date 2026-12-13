using Documenta.Infrastructure.Coordination;
using Documenta.Infrastructure.Normalization;
using Documenta.Domain.GatePass;
using Documenta.Web.Auth;

namespace Documenta.Web;

public sealed class ExpiryAlertOptions
{
    public const string SectionName = "GatePass:ExpiryAlerts";

    public bool Enabled { get; set; } = true;
    public int ScanIntervalMinutes { get; set; } = 15;
    public List<string> TenantIds { get; set; } = [];
}

internal sealed class ExpiryAlertBackgroundService(
    ExpiryAlertEvaluator evaluator,
    IExpiryAlertStore alertStore,
    INotificationDispatcher notifications,
    ExpiryAlertOptions options,
    AuthOptions authOptions,
    IDistributedLeaseProvider leaseProvider,
    ILogger<ExpiryAlertBackgroundService> logger) : BackgroundService
{
    private readonly string _instanceId = $"{Environment.MachineName}:{Guid.NewGuid():N}";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("GatePass background expiry alert worker is disabled.");
            return;
        }

        var intervalMinutes = Math.Clamp(options.ScanIntervalMinutes, 1, 1440);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("GatePass background expiry alert worker started (interval: {Interval}m).", intervalMinutes);
        }

        // Allow startup projection hydration to complete before the initial sweep
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
            await RunSweepSafeAsync(stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(intervalMinutes));
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await RunSweepSafeAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal graceful host shutdown.
        }
    }

    private async Task RunSweepSafeAsync(CancellationToken ct)
    {
        var leaseDuration = TimeSpan.FromMinutes(Math.Max(1, Math.Clamp(options.ScanIntervalMinutes, 1, 1440) - 0.5));
        if (!await leaseProvider.TryAcquireLeaseAsync("expiry-alert-sweep", _instanceId, leaseDuration, ct).ConfigureAwait(false))
        {
            return;
        }

        var tenants = ResolveConfiguredTenants();
        foreach (var tenantId in tenants)
        {
            try
            {
                var result = await evaluator.SweepTenantAsync(tenantId, ct: ct).ConfigureAwait(false);
                if (result.NewAlertsCount > 0)
                {
                    var active = await alertStore.GetAlertsAsync(tenantId, includeAcknowledged: false, ct: ct).ConfigureAwait(false);
                    foreach (var alert in active.Take(20))
                    {
                        await notifications.DispatchAsync(new NotificationPayload(
                            Guid.NewGuid(),
                            tenantId,
                            NotificationEventType.ExpiryAlertTriggered,
                            $"Expiry Alert ({alert.Bucket}): {alert.SubjectLabel} — {alert.RuleCode}",
                            $"{alert.SubjectLabel} ({alert.ContractorOrgId}) rule {alert.RuleCode} expires on {alert.ExpiresAtUtc:yyyy-MM-dd} ({alert.DaysRemaining}d remaining).",
                            alert.SubjectId,
                            alert.ContractorOrgId,
                            new Dictionary<string, string> { ["bucket"] = alert.Bucket.ToString(), ["ruleCode"] = alert.RuleCode },
                            DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
                    }
                }

                if ((result.NewAlertsCount > 0 || result.ResolvedAlertsCount > 0) && logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation(
                        "Expiry alert sweep for tenant {TenantId}: {Active} active ({New} new, {Resolved} resolved).",
                        tenantId,
                        result.ActiveAlertsCount,
                        result.NewAlertsCount,
                        result.ResolvedAlertsCount);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Expiry alert sweep failed for tenant {TenantId}.", tenantId);
            }
        }
    }

    private HashSet<string> ResolveConfiguredTenants()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var tid in options.TenantIds)
        {
            if (!string.IsNullOrWhiteSpace(tid))
            {
                set.Add(SlugNormalizer.Normalize(tid));
            }
        }

        var users = authOptions.Users.Count > 0 ? authOptions.Users : AuthOptions.DefaultDemoUsers;
        foreach (var user in users)
        {
            if (!string.IsNullOrWhiteSpace(user.TenantId))
            {
                set.Add(SlugNormalizer.Normalize(user.TenantId));
            }

            foreach (var tid in user.AuthorizedTenantIds)
            {
                if (!string.IsNullOrWhiteSpace(tid))
                {
                    set.Add(SlugNormalizer.Normalize(tid));
                }
            }
        }

        if (set.Count == 0)
        {
            set.Add(GatePassSampleSeeder.DefaultTenantId);
        }

        return set;
    }
}
