using System.Collections.Concurrent;
using Documenta.Infrastructure.Normalization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed partial class MongoGatePassReadStore(IMongoDatabase database) : IGatePassReadStore
{
    private readonly record struct TimedCacheEntry<T>(T Value, long ExpiresAtTicks);

    // Multi-replica safe short-TTL read-through caches, also invalidated immediately on local writes.
    private static readonly TimeSpan ProfileCacheTtl = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OrgCacheTtl = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SummaryCacheTtl = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<string, TimedCacheEntry<IReadOnlyList<ComplianceProfileView>>> _profilesCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TimedCacheEntry<ContractorOrgView?>> _orgCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TimedCacheEntry<GatePassTenantSummary>> _summaryCache = new(StringComparer.Ordinal);

    private readonly IMongoCollection<ProfileDoc> _profiles = database.GetCollection<ProfileDoc>("gp_profiles");
    private readonly IMongoCollection<ContractorOrgDoc> _orgs = database.GetCollection<ContractorOrgDoc>("gp_contractors");
    private readonly IMongoCollection<WorkerDoc> _workers = database.GetCollection<WorkerDoc>("gp_workers");
    private readonly IMongoCollection<EquipmentDoc> _equipment = database.GetCollection<EquipmentDoc>("gp_equipment");
    private readonly IMongoCollection<CredentialDoc> _credentials = database.GetCollection<CredentialDoc>("gp_credentials");
    private readonly IMongoCollection<GateLogDoc> _gateLogs = database.GetCollection<GateLogDoc>("gp_gate_logs");
    private readonly IMongoCollection<MusterDoc> _muster = database.GetCollection<MusterDoc>("gp_muster");
    private readonly IMongoCollection<EquipmentCheckDoc> _equipmentChecks = database.GetCollection<EquipmentCheckDoc>("gp_equipment_checks");

    public event Action? Changed;

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        await _profiles.Indexes.CreateOneAsync(
            new CreateIndexModel<ProfileDoc>(
                Builders<ProfileDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.Code),
                new CreateIndexOptions { Name = "ix_gp_profiles_tenant_code" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _orgs.Indexes.CreateOneAsync(
            new CreateIndexModel<ContractorOrgDoc>(
                Builders<ContractorOrgDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.ContractorOrgId),
                new CreateIndexOptions { Name = "ix_gp_orgs_tenant_org" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _workers.Indexes.CreateOneAsync(
            new CreateIndexModel<WorkerDoc>(
                Builders<WorkerDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.ContractorOrgId),
                new CreateIndexOptions { Name = "ix_gp_workers_tenant_org" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _equipment.Indexes.CreateOneAsync(
            new CreateIndexModel<EquipmentDoc>(
                Builders<EquipmentDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.ContractorOrgId),
                new CreateIndexOptions { Name = "ix_gp_equipment_tenant_org" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _credentials.Indexes.CreateOneAsync(
            new CreateIndexModel<CredentialDoc>(
                Builders<CredentialDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.SubjectScope)
                    .Ascending(x => x.SubjectId)
                    .Ascending(x => x.RuleCode),
                new CreateIndexOptions { Name = "ix_gp_credentials_tenant_subject_rule" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _credentials.Indexes.CreateOneAsync(
            new CreateIndexModel<CredentialDoc>(
                Builders<CredentialDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.ContractorOrgId)
                    .Ascending(x => x.Status)
                    .Descending(x => x.UpdatedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_credentials_tenant_org_status" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _gateLogs.Indexes.CreateOneAsync(
            new CreateIndexModel<GateLogDoc>(
                Builders<GateLogDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.ScanId),
                new CreateIndexOptions { Name = "ux_gp_gate_logs_tenant_scan", Unique = true }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _gateLogs.Indexes.CreateOneAsync(
            new CreateIndexModel<GateLogDoc>(
                Builders<GateLogDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.SiteId)
                    .Descending(x => x.CheckedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_gate_logs_tenant_site_time" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _gateLogs.Indexes.CreateOneAsync(
            new CreateIndexModel<GateLogDoc>(
                Builders<GateLogDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Descending(x => x.CheckedAtUtc)
                    .Descending(x => x.ChainVersion),
                new CreateIndexOptions { Name = "ix_gp_gate_logs_tenant_time" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _muster.Indexes.CreateOneAsync(
            new CreateIndexModel<MusterDoc>(
                Builders<MusterDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.SiteId)
                    .Ascending(x => x.SubjectScope)
                    .Ascending(x => x.SubjectId),
                new CreateIndexOptions { Name = "ux_gp_muster_tenant_site_subject", Unique = true }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _muster.Indexes.CreateOneAsync(
            new CreateIndexModel<MusterDoc>(
                Builders<MusterDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.IsOnSite)
                    .Ascending(x => x.SiteId),
                new CreateIndexOptions { Name = "ix_gp_muster_tenant_onsite" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _equipmentChecks.Indexes.CreateOneAsync(
            new CreateIndexModel<EquipmentCheckDoc>(
                Builders<EquipmentCheckDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.EquipmentId)
                    .Descending(x => x.InspectedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_equipment_checks_tenant_equip_time" }),
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await _profiles.DeleteManyAsync(FilterDefinition<ProfileDoc>.Empty, cancellationToken).ConfigureAwait(false);
        await _orgs.DeleteManyAsync(FilterDefinition<ContractorOrgDoc>.Empty, cancellationToken).ConfigureAwait(false);
        await _workers.DeleteManyAsync(FilterDefinition<WorkerDoc>.Empty, cancellationToken).ConfigureAwait(false);
        await _equipment.DeleteManyAsync(FilterDefinition<EquipmentDoc>.Empty, cancellationToken).ConfigureAwait(false);
        await _credentials.DeleteManyAsync(FilterDefinition<CredentialDoc>.Empty, cancellationToken).ConfigureAwait(false);
        await _gateLogs.DeleteManyAsync(FilterDefinition<GateLogDoc>.Empty, cancellationToken).ConfigureAwait(false);
        await _muster.DeleteManyAsync(FilterDefinition<MusterDoc>.Empty, cancellationToken).ConfigureAwait(false);
        await _equipmentChecks.DeleteManyAsync(FilterDefinition<EquipmentCheckDoc>.Empty, cancellationToken).ConfigureAwait(false);
        ClearAllCaches();
        Changed?.Invoke();
    }

    private void ClearAllCaches()
    {
        _profilesCache.Clear();
        _orgCache.Clear();
        _summaryCache.Clear();
    }

    private void InvalidateTenantCaches(string tenantId, bool profiles = false, bool orgs = false, string? orgId = null, bool summary = true)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        if (profiles)
        {
            _profilesCache.TryRemove(normTenant, out _);
        }

        if (orgs)
        {
            if (!string.IsNullOrWhiteSpace(orgId))
            {
                _orgCache.TryRemove($"{normTenant}:{SlugNormalizer.Normalize(orgId)}", out _);
            }
            else
            {
                var prefix = $"{normTenant}:";
                foreach (var key in _orgCache.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        _orgCache.TryRemove(key, out _);
                    }
                }
            }
        }

        if (summary)
        {
            _summaryCache.TryRemove(normTenant, out _);
        }
    }

    public async Task<IReadOnlyList<ComplianceProfileView>> GetProfilesAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        var normalized = SlugNormalizer.Normalize(tenantId);
        var nowTicks = DateTimeOffset.UtcNow.Ticks;
        if (_profilesCache.TryGetValue(normalized, out var cached) && cached.ExpiresAtTicks > nowTicks)
        {
            return cached.Value;
        }

        var docs = await _profiles.Find(x => x.TenantId == normalized).SortBy(x => x.Code).ToListAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ComplianceProfileView> result = docs.Select(d => d.ToView()).ToList();
        _profilesCache[normalized] = new TimedCacheEntry<IReadOnlyList<ComplianceProfileView>>(result, nowTicks + ProfileCacheTtl.Ticks);
        return result;
    }

    public async Task<ComplianceProfileView?> GetProfileByIdAsync(string tenantId, Guid profileId, CancellationToken cancellationToken = default)
    {
        var normalized = SlugNormalizer.Normalize(tenantId);
        var doc = await _profiles.Find(x => x.Id == profileId && x.TenantId == normalized).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<ContractorOrgView>> GetContractorOrgsAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        var normalized = SlugNormalizer.Normalize(tenantId);
        var docs = await _orgs.Find(x => x.TenantId == normalized).SortBy(x => x.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<ContractorOrgView?> GetContractorOrgAsync(string tenantId, string contractorOrgId, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normOrg = SlugNormalizer.Normalize(contractorOrgId);
        var cacheKey = $"{normTenant}:{normOrg}";
        var nowTicks = DateTimeOffset.UtcNow.Ticks;
        if (_orgCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAtTicks > nowTicks)
        {
            return cached.Value;
        }

        var doc = await _orgs.Find(x => x.TenantId == normTenant && x.ContractorOrgId == normOrg).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var view = doc?.ToView();
        _orgCache[cacheKey] = new TimedCacheEntry<ContractorOrgView?>(view, nowTicks + OrgCacheTtl.Ticks);
        return view;
    }

    public async Task<IReadOnlyList<WorkerView>> GetWorkersAsync(string tenantId, string? contractorOrgId = null, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var filter = Builders<WorkerDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<WorkerDoc>.Filter.Eq(x => x.ContractorOrgId, SlugNormalizer.Normalize(contractorOrgId));
        }
        var docs = await _workers.Find(filter).SortBy(x => x.FullName).ToListAsync(cancellationToken).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<WorkerView?> GetWorkerByIdAsync(string tenantId, Guid workerId, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var doc = await _workers.Find(x => x.Id == workerId && x.TenantId == normTenant).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<EquipmentView>> GetEquipmentAsync(string tenantId, string? contractorOrgId = null, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var filter = Builders<EquipmentDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<EquipmentDoc>.Filter.Eq(x => x.ContractorOrgId, SlugNormalizer.Normalize(contractorOrgId));
        }
        var docs = await _equipment.Find(filter).SortBy(x => x.Label).ToListAsync(cancellationToken).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<EquipmentView?> GetEquipmentByIdAsync(string tenantId, Guid equipmentId, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var doc = await _equipment.Find(x => x.Id == equipmentId && x.TenantId == normTenant).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsAsync(
        string tenantId,
        string? contractorOrgId = null,
        CredentialStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var filter = Builders<CredentialDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<CredentialDoc>.Filter.Eq(x => x.ContractorOrgId, SlugNormalizer.Normalize(contractorOrgId));
        }
        if (status is not null)
        {
            filter &= Builders<CredentialDoc>.Filter.Eq(x => x.Status, status.Value);
        }
        var docs = await _credentials.Find(filter).SortByDescending(x => x.UpdatedAtUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsForSubjectAsync(
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope subjectScope,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normOrg = SlugNormalizer.Normalize(contractorOrgId);
        var normSubject = SlugNormalizer.Normalize(subjectId);

        var fb = Builders<CredentialDoc>.Filter;
        var orgFilter = fb.Eq(x => x.TenantId, normTenant)
            & fb.Eq(x => x.SubjectScope, RuleSubjectScope.ContractorOrg)
            & fb.Eq(x => x.SubjectId, normOrg);
        var subjectFilter = fb.Eq(x => x.TenantId, normTenant)
            & fb.Eq(x => x.SubjectScope, subjectScope)
            & fb.Eq(x => x.SubjectId, normSubject);

        var docs = await _credentials
            .Find(fb.Or(orgFilter, subjectFilter))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return docs
            .OrderByDescending(d => d.UpdatedAtUtc)
            .Select(d => d.ToView())
            .ToList();
    }

    public async Task<ComplianceCredentialView?> GetCredentialByIdAsync(string tenantId, Guid credentialId, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var doc = await _credentials.Find(x => x.Id == credentialId && x.TenantId == normTenant).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<GatePassTenantSummary> GetSummaryAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var nowTicks = DateTimeOffset.UtcNow.Ticks;
        if (_summaryCache.TryGetValue(normTenant, out var cached) && cached.ExpiresAtTicks > nowTicks)
        {
            return cached.Value;
        }

        var profilesTask = _profiles.CountDocumentsAsync(x => x.TenantId == normTenant, cancellationToken: cancellationToken);
        var orgsTask = _orgs.CountDocumentsAsync(x => x.TenantId == normTenant, cancellationToken: cancellationToken);
        var solosTask = _orgs.CountDocumentsAsync(x => x.TenantId == normTenant && x.IsIndependent, cancellationToken: cancellationToken);
        var workersTask = _workers.CountDocumentsAsync(x => x.TenantId == normTenant, cancellationToken: cancellationToken);
        var equipmentTask = _equipment.CountDocumentsAsync(x => x.TenantId == normTenant, cancellationToken: cancellationToken);
        var pendingTask = _credentials.CountDocumentsAsync(x => x.TenantId == normTenant && x.Status == CredentialStatus.Submitted, cancellationToken: cancellationToken);
        var approvedTask = _credentials.CountDocumentsAsync(x => x.TenantId == normTenant && x.Status == CredentialStatus.Approved, cancellationToken: cancellationToken);

        await Task.WhenAll(profilesTask, orgsTask, solosTask, workersTask, equipmentTask, pendingTask, approvedTask).ConfigureAwait(false);

        var summary = new GatePassTenantSummary(
            normTenant,
            (int)await profilesTask.ConfigureAwait(false),
            (int)await orgsTask.ConfigureAwait(false),
            (int)await solosTask.ConfigureAwait(false),
            (int)await workersTask.ConfigureAwait(false),
            (int)await equipmentTask.ConfigureAwait(false),
            (int)await pendingTask.ConfigureAwait(false),
            (int)await approvedTask.ConfigureAwait(false));

        _summaryCache[normTenant] = new TimedCacheEntry<GatePassTenantSummary>(summary, nowTicks + SummaryCacheTtl.Ticks);
        return summary;
    }

    public async Task<IReadOnlyList<GateLogEntryView>> GetGateLogsAsync(
        string tenantId,
        string? siteId = null,
        GateDirection? direction = null,
        RuleSubjectScope? subjectScope = null,
        string? subjectId = null,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var filter = Builders<GateLogDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(siteId))
        {
            filter &= Builders<GateLogDoc>.Filter.Eq(x => x.SiteId, SlugNormalizer.Normalize(siteId));
        }

        if (direction is not null)
        {
            filter &= Builders<GateLogDoc>.Filter.Eq(x => x.Direction, direction.Value);
        }

        if (subjectScope is not null)
        {
            filter &= Builders<GateLogDoc>.Filter.Eq(x => x.SubjectScope, subjectScope.Value);
        }

        if (!string.IsNullOrWhiteSpace(subjectId))
        {
            filter &= Builders<GateLogDoc>.Filter.Eq(x => x.SubjectId, SlugNormalizer.Normalize(subjectId));
        }

        var query = _gateLogs
            .Find(filter)
            .Sort(Builders<GateLogDoc>.Sort.Descending(x => x.CheckedAtUtc).Descending(x => x.ChainVersion));

        if (limit > 0 && limit < int.MaxValue)
        {
            query = query.Limit(limit);
        }

        var docs = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<GateLogEntryView?> GetGateLogByScanIdAsync(string tenantId, Guid scanId, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var doc = await _gateLogs
            .Find(x => x.TenantId == normTenant && x.ScanId == scanId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<MusterEntryView>> GetMusterEntriesAsync(
        string tenantId,
        string? siteId = null,
        RuleSubjectScope? subjectScope = null,
        CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var filter = Builders<MusterDoc>.Filter.Eq(x => x.TenantId, normTenant)
            & Builders<MusterDoc>.Filter.Eq(x => x.IsOnSite, true);

        if (!string.IsNullOrWhiteSpace(siteId))
        {
            filter &= Builders<MusterDoc>.Filter.Eq(x => x.SiteId, SlugNormalizer.Normalize(siteId));
        }

        if (subjectScope is not null)
        {
            filter &= Builders<MusterDoc>.Filter.Eq(x => x.SubjectScope, subjectScope.Value);
        }

        var docs = await _muster
            .Find(filter)
            .SortByDescending(x => x.CheckedInAtUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<IReadOnlyList<EquipmentPreUseCheckView>> GetEquipmentPreUseChecksAsync(
        string tenantId,
        Guid equipmentId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var docs = await _equipmentChecks
            .Find(x => x.TenantId == normTenant && x.EquipmentId == equipmentId)
            .SortByDescending(x => x.InspectedAtUtc)
            .Limit(limit > 0 ? limit : 50)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }
}
