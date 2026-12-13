using Documenta.Infrastructure.Normalization;
using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed class GateCheckAggregate : AggregateRoot
{
    private Guid _id;
    private readonly HashSet<Guid> _processedScanIds = [];

    public override Guid Id => _id;
    public string TenantId { get; private set; } = string.Empty;
    public string SiteId { get; private set; } = string.Empty;

    public GateCheckAggregate()
    {
    }

    public static Guid GetSiteStreamId(string tenantId, string siteId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(siteId))
        {
            throw DomainError.Named("invalid-gate-request", "Site ID is required.");
        }

        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normSite = SlugNormalizer.Normalize(siteId);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"gate-check:{normTenant}:{normSite}"));
        return new Guid(hash[..16]);
    }

    public static Guid GetGateStreamId(string tenantId, string siteId, string gateId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(siteId) || string.IsNullOrWhiteSpace(gateId))
        {
            throw DomainError.Named("invalid-gate-request", "Site ID and Gate ID are required.");
        }

        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normSite = SlugNormalizer.Normalize(siteId);
        var normGate = SlugNormalizer.Normalize(gateId);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"gate-check:{normTenant}:{normSite}:{normGate}"));
        return new Guid(hash[..16]);
    }

    internal static GateCheckAggregate RestoreFromCache(
        Guid aggregateId,
        string tenantId,
        string siteId,
        int version,
        IEnumerable<Guid> processedScanIds)
    {
        var agg = new GateCheckAggregate
        {
            _id = aggregateId,
            TenantId = tenantId,
            SiteId = siteId,
            Version = version
        };
        foreach (var scanId in processedScanIds)
        {
            agg._processedScanIds.Add(scanId);
        }

        return agg;
    }

    internal IReadOnlyCollection<Guid> GetProcessedScanIdsSnapshot() => _processedScanIds;

    public bool HasProcessedScan(Guid scanId) => _processedScanIds.Contains(scanId);

    public void RecordCheck(
        Guid gateCheckAggregateId,
        Guid scanId,
        string tenantId,
        string siteId,
        string gateId,
        GateDirection direction,
        RuleSubjectScope? subjectScope,
        string subjectId,
        string subjectLabel,
        string contractorOrgId,
        string? photoStorageKey,
        int badgeVersion,
        bool signatureValid,
        string outcome,
        bool isOfflineSync,
        string? offlineOutcome,
        bool hasDiscrepancy,
        IReadOnlyList<string> discrepancyReasons,
        IReadOnlyList<ClearanceDeficiency> deficiencies,
        IReadOnlyList<ClearanceWarning> warnings,
        DateTimeOffset? validUntilUtc,
        DateTimeOffset checkedAtUtc,
        DateTimeOffset? syncedAtUtc,
        TenantActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (scanId == Guid.Empty)
        {
            throw DomainError.Named("invalid-gate-request", "Scan ID cannot be empty.");
        }

        if (_processedScanIds.Contains(scanId))
        {
            return;
        }

        if (gateCheckAggregateId == Guid.Empty)
        {
            throw DomainError.Named("invalid-gate-request", "GateCheckAggregateId cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(siteId))
        {
            throw DomainError.Named("invalid-gate-request", "Site ID is required.");
        }

        if (string.IsNullOrWhiteSpace(gateId))
        {
            throw DomainError.Named("invalid-gate-request", "Gate ID is required.");
        }

        var normalizedOutcome = outcome?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalizedOutcome is not ("GRANTED" or "DENIED"))
        {
            throw DomainError.Named("invalid-gate-request", "Outcome must be 'GRANTED' or 'DENIED'.");
        }

        string? normalizedOfflineOutcome = null;
        if (isOfflineSync)
        {
            normalizedOfflineOutcome = offlineOutcome?.Trim().ToUpperInvariant() ?? string.Empty;
            if (normalizedOfflineOutcome is not ("GRANTED" or "DENIED"))
            {
                throw DomainError.Named("invalid-gate-request", "OfflineOutcome must be 'GRANTED' or 'DENIED'.");
            }
        }

        var normalizedTenant = SlugNormalizer.Normalize(tenantId);
        var normalizedSite = SlugNormalizer.Normalize(siteId);

        if (_id != Guid.Empty && !string.Equals(TenantId, normalizedTenant, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainError.Named("tenant-forbidden", "Gate stream does not belong to tenant '{0}'.", normalizedTenant);
        }

        ApplyChange(new GateAccessCheckedEvent
        {
            GateCheckAggregateId = gateCheckAggregateId,
            ScanId = scanId,
            TenantId = normalizedTenant,
            SiteId = normalizedSite,
            GateId = gateId.Trim(),
            Direction = direction,
            SubjectScope = subjectScope,
            SubjectId = subjectId?.Trim() ?? string.Empty,
            SubjectLabel = string.IsNullOrWhiteSpace(subjectLabel) ? "Unknown" : subjectLabel.Trim(),
            ContractorOrgId = contractorOrgId?.Trim().ToLowerInvariant() ?? string.Empty,
            PhotoStorageKey = string.IsNullOrWhiteSpace(photoStorageKey) ? null : photoStorageKey.Trim(),
            BadgeVersion = badgeVersion,
            SignatureValid = signatureValid,
            Outcome = normalizedOutcome,
            IsOfflineSync = isOfflineSync,
            OfflineOutcome = normalizedOfflineOutcome,
            HasDiscrepancy = hasDiscrepancy,
            DiscrepancyReasons = discrepancyReasons ?? [],
            Deficiencies = deficiencies ?? [],
            Warnings = warnings ?? [],
            ValidUntilUtc = validUntilUtc,
            OccurredAtUtc = checkedAtUtc,
            SyncedAtUtc = syncedAtUtc,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    private void Apply(GateAccessCheckedEvent e)
    {
        _id = e.GateCheckAggregateId;
        TenantId = e.TenantId;
        SiteId = e.SiteId;
        _processedScanIds.Add(e.ScanId);
    }
}
