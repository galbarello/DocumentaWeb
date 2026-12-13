using System.Collections.Concurrent;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed class GateCheckCommandHandlers(IRepository<GateCheckAggregate> gateCheckRepo)
{
    private const int MaxConcurrencyRetries = 5;
    private const int MaxCachedScanIdsPerStream = 2048;

    private sealed class CachedStreamState(string tenantId, string siteId, int version)
    {
        public string TenantId { get; } = tenantId;
        public string SiteId { get; } = siteId;
        public int Version { get; set; } = version;
        public HashSet<Guid> RecentScanIds { get; } = [];
        public Queue<Guid> ScanOrder { get; } = [];

        public void TrackScan(Guid scanId)
        {
            if (!RecentScanIds.Add(scanId))
            {
                return;
            }

            ScanOrder.Enqueue(scanId);
            while (ScanOrder.Count > MaxCachedScanIdsPerStream)
            {
                RecentScanIds.Remove(ScanOrder.Dequeue());
            }
        }
    }

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _streamLocks = new();
    private readonly ConcurrentDictionary<Guid, CachedStreamState> _streamCache = new();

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
                var (agg, expectedVersion) = await LoadOrCreateAggregateAsync(cmd, ct).ConfigureAwait(false);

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
                    UpdateStreamCache(cmd.GateCheckAggregateId, agg, cmd.ScanId);
                    return;
                }
                catch (ConcurrencyException) when (attempt < MaxConcurrencyRetries - 1)
                {
                    // Multi-replica write conflict: evict local cache and reload fresh history from event store.
                    _streamCache.TryRemove(cmd.GateCheckAggregateId, out _);
                }
            }
        }
        finally
        {
            streamLock.Release();
        }
    }

    private async Task<(GateCheckAggregate Aggregate, int ExpectedVersion)> LoadOrCreateAggregateAsync(
        RecordGateCheckCommand cmd,
        CancellationToken ct)
    {
        if (_streamCache.TryGetValue(cmd.GateCheckAggregateId, out var cached))
        {
            var restored = GateCheckAggregate.RestoreFromCache(
                cmd.GateCheckAggregateId,
                cached.TenantId,
                cached.SiteId,
                cached.Version,
                cached.RecentScanIds);
            return (restored, cached.Version);
        }

        try
        {
            var agg = await gateCheckRepo.GetByIdAsync(cmd.GateCheckAggregateId, ct).ConfigureAwait(false);
            PopulateStreamCache(cmd.GateCheckAggregateId, agg);
            return (agg, agg.Version);
        }
        catch (AggregateNotFoundException)
        {
            return (new GateCheckAggregate(), -1);
        }
    }

    private void PopulateStreamCache(Guid aggregateId, GateCheckAggregate agg)
    {
        var state = new CachedStreamState(agg.TenantId, agg.SiteId, agg.Version);
        foreach (var scanId in agg.GetProcessedScanIdsSnapshot().TakeLast(MaxCachedScanIdsPerStream))
        {
            state.TrackScan(scanId);
        }

        _streamCache[aggregateId] = state;
    }

    private void UpdateStreamCache(Guid aggregateId, GateCheckAggregate agg, Guid scanId)
    {
        if (_streamCache.TryGetValue(aggregateId, out var existing))
        {
            existing.Version = agg.Version;
            existing.TrackScan(scanId);
            return;
        }

        var state = new CachedStreamState(agg.TenantId, agg.SiteId, agg.Version);
        state.TrackScan(scanId);
        _streamCache[aggregateId] = state;
    }
}
