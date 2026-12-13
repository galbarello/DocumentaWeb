using Documenta.Infrastructure.Normalization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed class InMemoryExpiryAlertStore : IExpiryAlertStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, ExpiryAlertRecord> _alertsByKey = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Changed;

    public Task<bool> UpsertActiveAsync(ExpiryAlertRecord candidate, CancellationToken ct = default)
    {
        bool isNew;
        lock (_lock)
        {
            if (_alertsByKey.TryGetValue(candidate.AlertKey, out var existing))
            {
                _alertsByKey[candidate.AlertKey] = candidate with
                {
                    Id = existing.Id,
                    FirstDetectedAtUtc = existing.FirstDetectedAtUtc,
                    AcknowledgedAtUtc = existing.AcknowledgedAtUtc,
                    AcknowledgedByActorId = existing.AcknowledgedByActorId
                };
                isNew = false;
            }
            else
            {
                _alertsByKey[candidate.AlertKey] = candidate;
                isNew = true;
            }
        }

        Changed?.Invoke();
        return Task.FromResult(isNew);
    }

    public Task<int> RemoveInactiveForTenantAsync(string tenantId, IReadOnlySet<string> activeKeys, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        int removed = 0;
        lock (_lock)
        {
            var toRemove = _alertsByKey.Values
                .Where(a => string.Equals(a.TenantId, normTenant, StringComparison.OrdinalIgnoreCase)
                    && !activeKeys.Contains(a.AlertKey))
                .Select(a => a.AlertKey)
                .ToList();

            foreach (var key in toRemove)
            {
                if (_alertsByKey.Remove(key))
                {
                    removed++;
                }
            }
        }

        if (removed > 0)
        {
            Changed?.Invoke();
        }

        return Task.FromResult(removed);
    }

    public Task<IReadOnlyList<ExpiryAlertRecord>> GetAlertsAsync(
        string tenantId,
        string? contractorOrgId = null,
        ExpiryAlertBucket? bucket = null,
        bool includeAcknowledged = false,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            IReadOnlyList<ExpiryAlertRecord> results = _alertsByKey.Values
                .Where(a => string.Equals(a.TenantId, normTenant, StringComparison.OrdinalIgnoreCase))
                .Where(a => string.IsNullOrWhiteSpace(contractorOrgId)
                    || string.Equals(a.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase))
                .Where(a => bucket is null || a.Bucket == bucket.Value)
                .Where(a => includeAcknowledged || !a.IsAcknowledged)
                .OrderBy(a => a.Bucket)
                .ThenBy(a => a.ExpiresAtUtc)
                .ToList();
            return Task.FromResult(results);
        }
    }

    public Task<ExpiryAlertRecord?> GetAlertByIdAsync(string tenantId, Guid alertId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            var match = _alertsByKey.Values.FirstOrDefault(a =>
                a.Id == alertId && string.Equals(a.TenantId, normTenant, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(match);
        }
    }

    public Task<ExpiryAlertRecord?> AcknowledgeAsync(
        string tenantId,
        Guid alertId,
        string actorId,
        DateTimeOffset acknowledgedAtUtc,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        ExpiryAlertRecord? updated = null;
        lock (_lock)
        {
            var match = _alertsByKey.Values.FirstOrDefault(a =>
                a.Id == alertId && string.Equals(a.TenantId, normTenant, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                updated = match with
                {
                    AcknowledgedAtUtc = match.AcknowledgedAtUtc ?? acknowledgedAtUtc,
                    AcknowledgedByActorId = match.AcknowledgedByActorId ?? actorId
                };
                _alertsByKey[match.AlertKey] = updated;
            }
        }

        if (updated is not null)
        {
            Changed?.Invoke();
        }

        return Task.FromResult(updated);
    }
}

public sealed class MongoExpiryAlertStore(IMongoDatabase database) : IExpiryAlertStore
{
    private readonly IMongoCollection<AlertDoc> _alerts = database.GetCollection<AlertDoc>("gp_expiry_alerts");

    public event Action? Changed;

    private sealed class AlertDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string AlertKey { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public RuleSubjectScope SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string SubjectLabel { get; set; } = string.Empty;
        public string RuleCode { get; set; } = string.Empty;
        public DateTimeOffset ExpiresAtUtc { get; set; }
        public int DaysRemaining { get; set; }
        public ExpiryAlertBucket Bucket { get; set; }
        public DateTimeOffset FirstDetectedAtUtc { get; set; }
        public DateTimeOffset LastEvaluatedAtUtc { get; set; }
        public DateTimeOffset? AcknowledgedAtUtc { get; set; }
        public string? AcknowledgedByActorId { get; set; }

        public ExpiryAlertRecord ToRecord() =>
            new(Id, AlertKey, TenantId, ContractorOrgId, SubjectScope, SubjectId, SubjectLabel, RuleCode,
                ExpiresAtUtc, DaysRemaining, Bucket, FirstDetectedAtUtc, LastEvaluatedAtUtc,
                AcknowledgedAtUtc, AcknowledgedByActorId);
    }

    public async Task EnsureIndexesAsync(CancellationToken ct = default)
    {
        await _alerts.Indexes.CreateOneAsync(
            new CreateIndexModel<AlertDoc>(
                Builders<AlertDoc>.IndexKeys.Ascending(x => x.AlertKey),
                new CreateIndexOptions { Name = "ix_gp_expiry_alerts_key", Unique = true }),
            cancellationToken: ct).ConfigureAwait(false);

        await _alerts.Indexes.CreateOneAsync(
            new CreateIndexModel<AlertDoc>(
                Builders<AlertDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.Bucket).Ascending(x => x.ExpiresAtUtc),
                new CreateIndexOptions { Name = "ix_gp_expiry_alerts_tenant_bucket" }),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<bool> UpsertActiveAsync(ExpiryAlertRecord candidate, CancellationToken ct = default)
    {
        var existing = await _alerts.Find(x => x.AlertKey == candidate.AlertKey).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (existing is not null)
        {
            await _alerts.UpdateOneAsync(
                x => x.Id == existing.Id,
                Builders<AlertDoc>.Update
                    .Set(x => x.SubjectLabel, candidate.SubjectLabel)
                    .Set(x => x.ExpiresAtUtc, candidate.ExpiresAtUtc)
                    .Set(x => x.DaysRemaining, candidate.DaysRemaining)
                    .Set(x => x.LastEvaluatedAtUtc, candidate.LastEvaluatedAtUtc),
                cancellationToken: ct).ConfigureAwait(false);
            Changed?.Invoke();
            return false;
        }

        await _alerts.InsertOneAsync(new AlertDoc
        {
            Id = candidate.Id,
            AlertKey = candidate.AlertKey,
            TenantId = candidate.TenantId,
            ContractorOrgId = candidate.ContractorOrgId,
            SubjectScope = candidate.SubjectScope,
            SubjectId = candidate.SubjectId,
            SubjectLabel = candidate.SubjectLabel,
            RuleCode = candidate.RuleCode,
            ExpiresAtUtc = candidate.ExpiresAtUtc,
            DaysRemaining = candidate.DaysRemaining,
            Bucket = candidate.Bucket,
            FirstDetectedAtUtc = candidate.FirstDetectedAtUtc,
            LastEvaluatedAtUtc = candidate.LastEvaluatedAtUtc,
            AcknowledgedAtUtc = candidate.AcknowledgedAtUtc,
            AcknowledgedByActorId = candidate.AcknowledgedByActorId
        }, cancellationToken: ct).ConfigureAwait(false);

        Changed?.Invoke();
        return true;
    }

    public async Task<int> RemoveInactiveForTenantAsync(string tenantId, IReadOnlySet<string> activeKeys, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var filter = Builders<AlertDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (activeKeys.Count > 0)
        {
            filter &= Builders<AlertDoc>.Filter.Nin(x => x.AlertKey, activeKeys);
        }

        var result = await _alerts.DeleteManyAsync(filter, ct).ConfigureAwait(false);
        if (result.DeletedCount > 0)
        {
            Changed?.Invoke();
        }

        return (int)result.DeletedCount;
    }

    public async Task<IReadOnlyList<ExpiryAlertRecord>> GetAlertsAsync(
        string tenantId,
        string? contractorOrgId = null,
        ExpiryAlertBucket? bucket = null,
        bool includeAcknowledged = false,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var filter = Builders<AlertDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<AlertDoc>.Filter.Eq(x => x.ContractorOrgId, SlugNormalizer.Normalize(contractorOrgId));
        }
        if (bucket is not null)
        {
            filter &= Builders<AlertDoc>.Filter.Eq(x => x.Bucket, bucket.Value);
        }
        if (!includeAcknowledged)
        {
            filter &= Builders<AlertDoc>.Filter.Eq(x => x.AcknowledgedAtUtc, null);
        }

        var docs = await _alerts.Find(filter)
            .SortBy(x => x.Bucket)
            .ThenBy(x => x.ExpiresAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return docs.Select(d => d.ToRecord()).ToList();
    }

    public async Task<ExpiryAlertRecord?> GetAlertByIdAsync(string tenantId, Guid alertId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var doc = await _alerts.Find(x => x.Id == alertId && x.TenantId == normTenant).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToRecord();
    }

    public async Task<ExpiryAlertRecord?> AcknowledgeAsync(
        string tenantId,
        Guid alertId,
        string actorId,
        DateTimeOffset acknowledgedAtUtc,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var existing = await _alerts.Find(x => x.Id == alertId && x.TenantId == normTenant).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (existing is null)
        {
            return null;
        }

        if (existing.AcknowledgedAtUtc is null)
        {
            await _alerts.UpdateOneAsync(
                x => x.Id == alertId && x.TenantId == normTenant,
                Builders<AlertDoc>.Update
                    .Set(x => x.AcknowledgedAtUtc, acknowledgedAtUtc)
                    .Set(x => x.AcknowledgedByActorId, actorId),
                cancellationToken: ct).ConfigureAwait(false);

            existing.AcknowledgedAtUtc = acknowledgedAtUtc;
            existing.AcknowledgedByActorId = actorId;
            Changed?.Invoke();
        }

        return existing.ToRecord();
    }
}

