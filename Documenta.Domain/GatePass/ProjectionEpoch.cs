using System.Collections.Concurrent;
using Documenta.Infrastructure.Normalization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

/// <summary>
/// Tracks a lightweight monotonic projection epoch per tenant, bumped whenever
/// <see cref="GatePassReadModelProjector"/> applies a <see cref="GatePassEvent"/> (<c>ADR-0033</c>).
/// </summary>
public interface IProjectionEpochStore
{
    Task<long> GetEpochAsync(string tenantId, CancellationToken ct = default);

    Task<long> IncrementAsync(string tenantId, CancellationToken ct = default);
}

public sealed class InMemoryProjectionEpochStore : IProjectionEpochStore
{
    private readonly ConcurrentDictionary<string, long> _epochs = new(StringComparer.OrdinalIgnoreCase);

    public Task<long> GetEpochAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        return Task.FromResult(_epochs.GetValueOrDefault(norm, 0L));
    }

    public Task<long> IncrementAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var next = _epochs.AddOrUpdate(norm, 1L, (_, current) => current + 1L);
        return Task.FromResult(next);
    }
}

public sealed class MongoProjectionEpochStore(IMongoDatabase database) : IProjectionEpochStore
{
    private readonly IMongoCollection<EpochDoc> _collection = database.GetCollection<EpochDoc>("gp_tenant_epochs");

    [BsonIgnoreExtraElements]
    private sealed class EpochDoc
    {
        [BsonId]
        public string TenantId { get; set; } = string.Empty;
        public long Epoch { get; set; }
    }

    public async Task<long> GetEpochAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var doc = await _collection.Find(d => d.TenantId == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.Epoch ?? 0L;
    }

    public async Task<long> IncrementAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var doc = await _collection.FindOneAndUpdateAsync(
            Builders<EpochDoc>.Filter.Eq(d => d.TenantId, norm),
            Builders<EpochDoc>.Update.Inc(d => d.Epoch, 1L),
            new FindOneAndUpdateOptions<EpochDoc> { IsUpsert = true, ReturnDocument = ReturnDocument.After },
            ct).ConfigureAwait(false);
        return doc.Epoch;
    }
}
