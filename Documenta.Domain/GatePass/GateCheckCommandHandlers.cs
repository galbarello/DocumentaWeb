using System.Collections.Concurrent;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed class GateCheckCommandHandlers(IRepository<GateCheckAggregate> gateCheckRepo)
{
    private const int MaxConcurrencyRetries = 5;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _streamLocks = new();

    public void RegisterOn(IBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bus.RegisterHandler<RecordGateCheckCommand>(HandleAsync);
    }

    public async Task HandleAsync(RecordGateCheckCommand cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        TenantAuthorizationGuard.EnsureGateController(cmd.Actor, cmd.TenantId, cmd.SiteId);

        var streamLock = _streamLocks.GetOrAdd(cmd.GateCheckAggregateId, static _ => new SemaphoreSlim(1, 1));
        await streamLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; attempt < MaxConcurrencyRetries; attempt++)
            {
                GateCheckAggregate agg;
                int expectedVersion;
                try
                {
                    agg = await gateCheckRepo.GetByIdAsync(cmd.GateCheckAggregateId, ct).ConfigureAwait(false);
                    expectedVersion = agg.Version;
                }
                catch (AggregateNotFoundException)
                {
                    agg = new GateCheckAggregate();
                    expectedVersion = -1;
                }

                if (agg.Id != Guid.Empty && !string.Equals(agg.TenantId, cmd.TenantId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw DomainError.Named(
                        "tenant-forbidden",
                        "Resource does not belong to tenant '{0}'.",
                        cmd.TenantId);
                }

                if (agg.HasProcessedScan(cmd.ScanId))
                {
                    return;
                }

                agg.RecordCheck(
                    cmd.GateCheckAggregateId,
                    cmd.ScanId,
                    cmd.TenantId,
                    cmd.SiteId,
                    cmd.GateId,
                    cmd.Direction,
                    cmd.SubjectScope,
                    cmd.SubjectId,
                    cmd.SubjectLabel,
                    cmd.ContractorOrgId,
                    cmd.PhotoStorageKey,
                    cmd.BadgeVersion,
                    cmd.SignatureValid,
                    cmd.Outcome,
                    cmd.IsOfflineSync,
                    cmd.OfflineOutcome,
                    cmd.HasDiscrepancy,
                    cmd.DiscrepancyReasons,
                    cmd.Deficiencies,
                    cmd.Warnings,
                    cmd.ValidUntilUtc,
                    cmd.CheckedAtUtc,
                    cmd.SyncedAtUtc,
                    cmd.Actor);

                try
                {
                    await gateCheckRepo.SaveAsync(agg, expectedVersion, ct).ConfigureAwait(false);
                    return;
                }
                catch (ConcurrencyException) when (attempt < MaxConcurrencyRetries - 1)
                {
                    // Retry with latest aggregate history
                }
            }
        }
        finally
        {
            streamLock.Release();
        }
    }
}
