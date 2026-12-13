using System.Collections.Concurrent;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Infrastructure.Coordination;

public interface IDistributedLeaseProvider
{
    Task<bool> TryAcquireLeaseAsync(
        string leaseKey,
        string ownerId,
        TimeSpan duration,
        CancellationToken cancellationToken = default);
}

public sealed class InMemoryDistributedLeaseProvider : IDistributedLeaseProvider
{
    private readonly record struct LeaseEntry(string OwnerId, DateTimeOffset ExpiresAtUtc);
    private readonly ConcurrentDictionary<string, LeaseEntry> _leases = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public Task<bool> TryAcquireLeaseAsync(
        string leaseKey,
        string ownerId,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        cancellationToken.ThrowIfCancellationRequested();

        var now = DateTimeOffset.UtcNow;
        var nextExpiry = now.Add(duration);

        lock (_lock)
        {
            if (_leases.TryGetValue(leaseKey, out var existing)
                && existing.ExpiresAtUtc > now
                && !string.Equals(existing.OwnerId, ownerId, StringComparison.Ordinal))
            {
                return Task.FromResult(false);
            }

            _leases[leaseKey] = new LeaseEntry(ownerId, nextExpiry);
            return Task.FromResult(true);
        }
    }
}

public sealed class MongoDistributedLeaseProvider(IMongoDatabase database) : IDistributedLeaseProvider
{
    private readonly IMongoCollection<LeaseDoc> _leases = database.GetCollection<LeaseDoc>("gp_leases");

    [BsonIgnoreExtraElements]
    private sealed class LeaseDoc
    {
        [BsonId]
        public string LeaseKey { get; set; } = string.Empty;
        public string OwnerId { get; set; } = string.Empty;
        public DateTimeOffset AcquiredAtUtc { get; set; }
        public DateTimeOffset ExpiresAtUtc { get; set; }
    }

    public Task EnsureIndexesAsync(CancellationToken cancellationToken = default) =>
        _leases.Indexes.CreateOneAsync(
            new CreateIndexModel<LeaseDoc>(
                Builders<LeaseDoc>.IndexKeys.Ascending(x => x.ExpiresAtUtc),
                new CreateIndexOptions { Name = "ix_gp_leases_expires" }),
            cancellationToken: cancellationToken);

    public async Task<bool> TryAcquireLeaseAsync(
        string leaseKey,
        string ownerId,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.Add(duration);

        var fb = Builders<LeaseDoc>.Filter;
        var filter = fb.Eq(x => x.LeaseKey, leaseKey)
            & (fb.Lte(x => x.ExpiresAtUtc, now) | fb.Eq(x => x.OwnerId, ownerId));

        var update = Builders<LeaseDoc>.Update
            .SetOnInsert(x => x.LeaseKey, leaseKey)
            .Set(x => x.OwnerId, ownerId)
            .Set(x => x.AcquiredAtUtc, now)
            .Set(x => x.ExpiresAtUtc, expiresAt);

        try
        {
            var result = await _leases.UpdateOneAsync(
                filter,
                update,
                new UpdateOptions { IsUpsert = true },
                cancellationToken).ConfigureAwait(false);
            return result.MatchedCount > 0 || result.UpsertedId is not null;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // Another replica holds an active, non-expired lease.
            return false;
        }
    }
}
