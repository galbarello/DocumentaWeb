using System.Security.Cryptography;
using Documenta.Infrastructure.Normalization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed class MongoSubjectPiiKeyStore(IMongoDatabase database) : ISubjectPiiKeyStore
{
    private readonly IMongoCollection<KeyDoc> _collection = database.GetCollection<KeyDoc>("gp_subject_keys");

    [BsonIgnoreExtraElements]
    private sealed class KeyDoc
    {
        [BsonId]
        public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string SubjectId { get; set; } = string.Empty;
        public string KeyBase64 { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    private static string CompositeId(string tenantId, string subjectId) =>
        $"{SlugNormalizer.Normalize(tenantId)}:{subjectId.Trim()}";

    public async Task<byte[]> GetOrCreateKeyAsync(string tenantId, string subjectId, CancellationToken ct = default)
    {
        var id = CompositeId(tenantId, subjectId);
        var existing = await _collection.Find(d => d.Id == id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return Convert.FromBase64String(existing.KeyBase64);
        }

        var raw = RandomNumberGenerator.GetBytes(32);
        var doc = new KeyDoc
        {
            Id = id,
            TenantId = SlugNormalizer.Normalize(tenantId),
            SubjectId = subjectId.Trim(),
            KeyBase64 = Convert.ToBase64String(raw)
        };
        await _collection.ReplaceOneAsync(d => d.Id == id, doc, new ReplaceOptions { IsUpsert = true }, ct).ConfigureAwait(false);
        return raw;
    }

    public async Task<byte[]?> GetKeyAsync(string tenantId, string subjectId, CancellationToken ct = default)
    {
        var id = CompositeId(tenantId, subjectId);
        var doc = await _collection.Find(d => d.Id == id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null ? null : Convert.FromBase64String(doc.KeyBase64);
    }

    public async Task<bool> DeleteKeyAsync(string tenantId, string subjectId, CancellationToken ct = default)
    {
        var id = CompositeId(tenantId, subjectId);
        var res = await _collection.DeleteOneAsync(d => d.Id == id, ct).ConfigureAwait(false);
        return res.DeletedCount > 0;
    }
}

public sealed class MongoConsentRecordStore(IMongoDatabase database) : IConsentRecordStore
{
    private readonly IMongoCollection<ConsentDoc> _collection = database.GetCollection<ConsentDoc>("gp_consent_records");

    [BsonIgnoreExtraElements]
    private sealed class ConsentDoc
    {
        public string TenantId { get; set; } = string.Empty;
        public RuleSubjectScope SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string NoticeVersion { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
        public string ActorId { get; set; } = string.Empty;
        public DateTime ConsentedAtUtc { get; set; }
    }

    public async Task RecordAsync(ConsentRecordView record, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(record.TenantId);
        await _collection.InsertOneAsync(new ConsentDoc
        {
            TenantId = norm,
            SubjectScope = record.SubjectScope,
            SubjectId = record.SubjectId,
            NoticeVersion = record.NoticeVersion,
            Channel = record.Channel,
            ActorId = record.ActorId,
            ConsentedAtUtc = record.ConsentedAtUtc.UtcDateTime
        }, cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ConsentRecordView>> ListByTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var docs = await _collection.Find(d => d.TenantId == norm).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => new ConsentRecordView(
            d.TenantId,
            d.SubjectScope,
            d.SubjectId,
            d.NoticeVersion,
            d.Channel,
            d.ActorId,
            new DateTimeOffset(DateTime.SpecifyKind(d.ConsentedAtUtc, DateTimeKind.Utc)))).ToList();
    }
}

public sealed class MongoTenantRetentionPolicyStore(IMongoDatabase database) : ITenantRetentionPolicyStore
{
    private readonly IMongoCollection<RetentionDoc> _collection = database.GetCollection<RetentionDoc>("gp_retention_policies");

    [BsonIgnoreExtraElements]
    private sealed class RetentionDoc
    {
        [BsonId]
        public string TenantId { get; set; } = string.Empty;
        public int DefaultEvidenceRetentionDays { get; set; } = 1825;
        public int InactiveWorkerAutoShredDays { get; set; } = 3650;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public string UpdatedByActorId { get; set; } = "system";
    }

    public async Task<TenantRetentionPolicy> GetAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var d = await _collection.Find(x => x.TenantId == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return d is null
            ? new TenantRetentionPolicy(norm)
            : new TenantRetentionPolicy(
                d.TenantId,
                d.DefaultEvidenceRetentionDays,
                d.InactiveWorkerAutoShredDays,
                new DateTimeOffset(DateTime.SpecifyKind(d.UpdatedAtUtc, DateTimeKind.Utc)),
                d.UpdatedByActorId);
    }

    public async Task UpsertAsync(TenantRetentionPolicy policy, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(policy.TenantId);
        await _collection.ReplaceOneAsync(
            x => x.TenantId == norm,
            new RetentionDoc
            {
                TenantId = norm,
                DefaultEvidenceRetentionDays = policy.DefaultEvidenceRetentionDays,
                InactiveWorkerAutoShredDays = policy.InactiveWorkerAutoShredDays,
                UpdatedAtUtc = (policy.UpdatedAtUtc ?? DateTimeOffset.UtcNow).UtcDateTime,
                UpdatedByActorId = policy.UpdatedByActorId
            },
            new ReplaceOptions { IsUpsert = true },
            ct).ConfigureAwait(false);
    }
}
