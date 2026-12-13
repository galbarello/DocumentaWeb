using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Observability;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public enum ExpiryAlertBucket
{
    Expired = 0,
    Days1 = 1,
    Days7 = 7,
    Days14 = 14,
    Days30 = 30
}

public sealed record ExpiryAlertRecord(
    Guid Id,
    string AlertKey,
    string TenantId,
    string ContractorOrgId,
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string SubjectLabel,
    string RuleCode,
    DateTimeOffset ExpiresAtUtc,
    int DaysRemaining,
    ExpiryAlertBucket Bucket,
    DateTimeOffset FirstDetectedAtUtc,
    DateTimeOffset LastEvaluatedAtUtc,
    DateTimeOffset? AcknowledgedAtUtc = null,
    string? AcknowledgedByActorId = null)
{
    public bool IsAcknowledged => AcknowledgedAtUtc is not null;
}

public sealed record ExpiryAlertSweepResult(
    string TenantId,
    DateTimeOffset EvaluatedAtUtc,
    int ActiveAlertsCount,
    int NewAlertsCount,
    int ResolvedAlertsCount);

public interface IExpiryAlertStore
{
    event Action? Changed;

    Task<bool> UpsertActiveAsync(ExpiryAlertRecord candidate, CancellationToken ct = default);
    Task<int> RemoveInactiveForTenantAsync(string tenantId, IReadOnlySet<string> activeKeys, CancellationToken ct = default);
    Task<IReadOnlyList<ExpiryAlertRecord>> GetAlertsAsync(
        string tenantId,
        string? contractorOrgId = null,
        ExpiryAlertBucket? bucket = null,
        bool includeAcknowledged = false,
        CancellationToken ct = default);
    Task<ExpiryAlertRecord?> GetAlertByIdAsync(string tenantId, Guid alertId, CancellationToken ct = default);
    Task<ExpiryAlertRecord?> AcknowledgeAsync(string tenantId, Guid alertId, string actorId, DateTimeOffset acknowledgedAtUtc, CancellationToken ct = default);
}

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
        var normTenant = tenantId.Trim().ToLowerInvariant();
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
        var normTenant = tenantId.Trim().ToLowerInvariant();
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
        var normTenant = tenantId.Trim().ToLowerInvariant();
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
        var normTenant = tenantId.Trim().ToLowerInvariant();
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
        var normTenant = tenantId.Trim().ToLowerInvariant();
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
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var filter = Builders<AlertDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<AlertDoc>.Filter.Eq(x => x.ContractorOrgId, contractorOrgId.Trim().ToLowerInvariant());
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
        var normTenant = tenantId.Trim().ToLowerInvariant();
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
        var normTenant = tenantId.Trim().ToLowerInvariant();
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

public sealed class ExpiryAlertEvaluator(IGatePassReadStore readStore, IExpiryAlertStore alertStore)
{
    public static ExpiryAlertBucket? ClassifyBucket(DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc)
    {
        var remaining = expiresAtUtc - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            return ExpiryAlertBucket.Expired;
        }

        if (remaining <= TimeSpan.FromDays(1))
        {
            return ExpiryAlertBucket.Days1;
        }

        if (remaining <= TimeSpan.FromDays(7))
        {
            return ExpiryAlertBucket.Days7;
        }

        if (remaining <= TimeSpan.FromDays(14))
        {
            return ExpiryAlertBucket.Days14;
        }

        if (remaining <= TimeSpan.FromDays(30))
        {
            return ExpiryAlertBucket.Days30;
        }

        return null;
    }

    public static string BuildAlertKey(
        string tenantId,
        RuleSubjectScope scope,
        string subjectId,
        string ruleCode,
        ExpiryAlertBucket bucket) =>
        $"{tenantId.Trim().ToLowerInvariant()}:{scope}:{subjectId.Trim().ToLowerInvariant()}:{ruleCode.Trim().ToUpperInvariant()}:{bucket}";

    public async Task<ExpiryAlertSweepResult> SweepTenantAsync(
        string tenantId,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        var normTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var now = asOfUtc ?? DateTimeOffset.UtcNow;

        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("gatepass.expiry.sweep");
        activity?.SetTag("tenant.id", normTenant);

        var orgs = await readStore.GetContractorOrgsAsync(normTenant, ct).ConfigureAwait(false);
        var workers = await readStore.GetWorkersAsync(normTenant, cancellationToken: ct).ConfigureAwait(false);
        var equipment = await readStore.GetEquipmentAsync(normTenant, cancellationToken: ct).ConfigureAwait(false);
        var approvedCreds = await readStore.GetCredentialsAsync(normTenant, status: CredentialStatus.Approved, cancellationToken: ct).ConfigureAwait(false);

        var orgLabels = orgs
            .GroupBy(o => o.ContractorOrgId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.UpdatedAtUtc).First().Name, StringComparer.OrdinalIgnoreCase);
        var workerLabels = workers.ToDictionary(w => w.Id.ToString(), w => w.FullName, StringComparer.OrdinalIgnoreCase);
        var equipLabels = equipment.ToDictionary(e => e.Id.ToString(), e => e.Label, StringComparer.OrdinalIgnoreCase);

        var activeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int newCount = 0;

        // 1. Approved credentials (deduplicated per subject + rule using the latest/longest expiry)
        var latestApprovedPerSubjectRule = approvedCreds
            .Where(c => c.ExpiresAtUtc is not null)
            .GroupBy(c => (c.SubjectScope, SubjectId: c.SubjectId.ToLowerInvariant(), RuleCode: c.RuleCode.ToUpperInvariant()))
            .Select(g => g.OrderByDescending(c => c.ExpiresAtUtc!.Value).ThenByDescending(c => c.UpdatedAtUtc).First());

        foreach (var cred in latestApprovedPerSubjectRule)
        {
            var bucket = ClassifyBucket(cred.ExpiresAtUtc!.Value, now);
            if (bucket is null)
            {
                continue;
            }

            var label = cred.SubjectScope switch
            {
                RuleSubjectScope.ContractorOrg => orgLabels.GetValueOrDefault(cred.SubjectId, cred.ContractorOrgId),
                RuleSubjectScope.Worker => workerLabels.GetValueOrDefault(cred.SubjectId, cred.SubjectId),
                RuleSubjectScope.Equipment => equipLabels.GetValueOrDefault(cred.SubjectId, cred.SubjectId),
                _ => cred.SubjectId
            };

            if (await UpsertAlertAsync(normTenant, cred.ContractorOrgId, cred.SubjectScope, cred.SubjectId, label, cred.RuleCode, cred.ExpiresAtUtc.Value, bucket.Value, now, activeKeys, ct).ConfigureAwait(false))
            {
                newCount++;
            }
        }

        // 2. Active contractor organization contract windows
        foreach (var org in orgs
            .GroupBy(o => o.ContractorOrgId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.UpdatedAtUtc).First())
            .Where(o => o.Status == SubjectStatus.Active && o.ContractEndUtc is not null))
        {
            var bucket = ClassifyBucket(org.ContractEndUtc!.Value, now);
            if (bucket is null)
            {
                continue;
            }

            if (await UpsertAlertAsync(normTenant, org.ContractorOrgId, RuleSubjectScope.ContractorOrg, org.ContractorOrgId, org.Name, "CONTRACT-WINDOW", org.ContractEndUtc.Value, bucket.Value, now, activeKeys, ct).ConfigureAwait(false))
            {
                newCount++;
            }
        }

        // 3. Active emergency waivers on workers & equipment
        foreach (var worker in workers.Where(w => w.Status == SubjectStatus.Active))
        {
            foreach (var waiver in worker.Waivers)
            {
                var bucket = ClassifyBucket(waiver.ExpiresAtUtc, now);
                if (bucket is null || bucket == ExpiryAlertBucket.Expired)
                {
                    continue;
                }

                if (await UpsertAlertAsync(normTenant, worker.ContractorOrgId, RuleSubjectScope.Worker, worker.Id.ToString(), worker.FullName, $"WAIVER:{waiver.RuleCode}", waiver.ExpiresAtUtc, bucket.Value, now, activeKeys, ct).ConfigureAwait(false))
                {
                    newCount++;
                }
            }
        }

        foreach (var eq in equipment.Where(e => e.Status == EquipmentStatus.Operational))
        {
            foreach (var waiver in eq.Waivers)
            {
                var bucket = ClassifyBucket(waiver.ExpiresAtUtc, now);
                if (bucket is null || bucket == ExpiryAlertBucket.Expired)
                {
                    continue;
                }

                if (await UpsertAlertAsync(normTenant, eq.ContractorOrgId, RuleSubjectScope.Equipment, eq.Id.ToString(), eq.Label, $"WAIVER:{waiver.RuleCode}", waiver.ExpiresAtUtc, bucket.Value, now, activeKeys, ct).ConfigureAwait(false))
                {
                    newCount++;
                }
            }
        }

        var resolvedCount = await alertStore.RemoveInactiveForTenantAsync(normTenant, activeKeys, ct).ConfigureAwait(false);
        activity?.SetTag("alerts.active", activeKeys.Count);
        activity?.SetTag("alerts.new", newCount);
        activity?.SetTag("alerts.resolved", resolvedCount);
        DocumentaTelemetry.ExpiryAlertsSweepActive.Record(
            activeKeys.Count,
            new KeyValuePair<string, object?>("tenant_id", normTenant));
        return new ExpiryAlertSweepResult(normTenant, now, activeKeys.Count, newCount, resolvedCount);
    }

    public async Task<ExpiryAlertRecord> AcknowledgeAsync(
        string tenantId,
        Guid alertId,
        TenantActorContext actor,
        CancellationToken ct = default)
    {
        var normTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        TenantAuthorizationGuard.EnsureTenantAccess(actor, normTenant);

        var alert = await alertStore.GetAlertByIdAsync(normTenant, alertId, ct).ConfigureAwait(false);
        if (alert is null)
        {
            throw DomainError.Named("alert-not-found", "Expiry alert '{0}' was not found in tenant '{1}'.", alertId, normTenant);
        }

        var canAcknowledge = actor.CanManageHostTenant(normTenant)
            || actor.CanReviewCompliance(normTenant)
            || actor.CanManageContractorOrg(normTenant, alert.ContractorOrgId);

        if (!canAcknowledge)
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' is not authorized to acknowledge expiry alert '{1}'.",
                actor.ActorId,
                alertId);
        }

        var updated = await alertStore.AcknowledgeAsync(normTenant, alertId, actor.ActorId, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
        return updated ?? alert;
    }

    private async Task<bool> UpsertAlertAsync(
        string normTenant,
        string contractorOrgId,
        RuleSubjectScope scope,
        string subjectId,
        string subjectLabel,
        string ruleCode,
        DateTimeOffset expiresAtUtc,
        ExpiryAlertBucket bucket,
        DateTimeOffset now,
        HashSet<string> activeKeys,
        CancellationToken ct)
    {
        var key = BuildAlertKey(normTenant, scope, subjectId, ruleCode, bucket);
        activeKeys.Add(key);

        var daysRemaining = (int)Math.Ceiling((expiresAtUtc - now).TotalDays);
        if (expiresAtUtc <= now)
        {
            daysRemaining = (int)Math.Floor((expiresAtUtc - now).TotalDays);
        }

        var candidate = new ExpiryAlertRecord(
            Id: Guid.NewGuid(),
            AlertKey: key,
            TenantId: normTenant,
            ContractorOrgId: contractorOrgId.Trim().ToLowerInvariant(),
            SubjectScope: scope,
            SubjectId: subjectId,
            SubjectLabel: subjectLabel,
            RuleCode: ruleCode.Trim().ToUpperInvariant(),
            ExpiresAtUtc: expiresAtUtc,
            DaysRemaining: daysRemaining,
            Bucket: bucket,
            FirstDetectedAtUtc: now,
            LastEvaluatedAtUtc: now);

        return await alertStore.UpsertActiveAsync(candidate, ct).ConfigureAwait(false);
    }
}
