using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Web.Auth;

public sealed class RefreshTokenRecord
{
    [BsonId]
    public ObjectId Id { get; set; }

    public string TokenHash { get; set; } = string.Empty;
    public string FamilyId { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
    public string? ReplacedByTokenHash { get; set; }

    public bool IsRevoked => RevokedAtUtc is not null;
    public bool IsExpired(DateTimeOffset nowUtc) => ExpiresAtUtc <= nowUtc;
}

public sealed record IssuedRefreshToken(string RawToken, RefreshTokenRecord Record);

public interface IRefreshTokenStore
{
    Task SaveAsync(RefreshTokenRecord record, CancellationToken cancellationToken = default);
    Task<RefreshTokenRecord?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default);
    Task MarkRotatedAsync(string tokenHash, string replacedByHash, DateTimeOffset revokedAtUtc, CancellationToken cancellationToken = default);
    Task RevokeFamilyAsync(string familyId, DateTimeOffset revokedAtUtc, CancellationToken cancellationToken = default);
}

public static class RefreshTokenCrypto
{
    public static (string RawToken, string TokenHash) GenerateToken()
    {
        var rawBytes = RandomNumberGenerator.GetBytes(32);
        var rawToken = Convert.ToBase64String(rawBytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        return (rawToken, HashToken(rawToken));
    }

    public static string HashToken(string rawToken) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}

public sealed class InMemoryRefreshTokenStore : IRefreshTokenStore
{
    private readonly ConcurrentDictionary<string, RefreshTokenRecord> _tokens = new(StringComparer.Ordinal);

    public Task SaveAsync(RefreshTokenRecord record, CancellationToken cancellationToken = default)
    {
        _tokens[record.TokenHash] = record;
        return Task.CompletedTask;
    }

    public Task<RefreshTokenRecord?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        _tokens.TryGetValue(tokenHash, out var record);
        return Task.FromResult(record);
    }

    public Task MarkRotatedAsync(string tokenHash, string replacedByHash, DateTimeOffset revokedAtUtc, CancellationToken cancellationToken = default)
    {
        if (_tokens.TryGetValue(tokenHash, out var existing))
        {
            existing.RevokedAtUtc = revokedAtUtc;
            existing.ReplacedByTokenHash = replacedByHash;
        }

        return Task.CompletedTask;
    }

    public Task RevokeFamilyAsync(string familyId, DateTimeOffset revokedAtUtc, CancellationToken cancellationToken = default)
    {
        foreach (var record in _tokens.Values.Where(r => r.FamilyId == familyId && r.RevokedAtUtc is null))
        {
            record.RevokedAtUtc = revokedAtUtc;
        }

        return Task.CompletedTask;
    }
}

public sealed class MongoRefreshTokenStore(IMongoDatabase database, string collectionName = "refresh_tokens") : IRefreshTokenStore
{
    private readonly IMongoCollection<RefreshTokenRecord> _collection =
        database.GetCollection<RefreshTokenRecord>(collectionName);

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        var hashIndex = new CreateIndexModel<RefreshTokenRecord>(
            Builders<RefreshTokenRecord>.IndexKeys.Ascending(r => r.TokenHash),
            new CreateIndexOptions { Name = "ux_refresh_token_hash", Unique = true });

        var familyIndex = new CreateIndexModel<RefreshTokenRecord>(
            Builders<RefreshTokenRecord>.IndexKeys.Ascending(r => r.FamilyId),
            new CreateIndexOptions { Name = "ix_refresh_token_family" });

        await _collection.Indexes.CreateManyAsync([hashIndex, familyIndex], cancellationToken)
            .ConfigureAwait(false);
    }

    public Task SaveAsync(RefreshTokenRecord record, CancellationToken cancellationToken = default) =>
        _collection.InsertOneAsync(record, cancellationToken: cancellationToken);

    public Task<RefreshTokenRecord?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        _collection.Find(r => r.TokenHash == tokenHash).FirstOrDefaultAsync(cancellationToken)!;

    public Task MarkRotatedAsync(string tokenHash, string replacedByHash, DateTimeOffset revokedAtUtc, CancellationToken cancellationToken = default)
    {
        var update = Builders<RefreshTokenRecord>.Update
            .Set(r => r.RevokedAtUtc, revokedAtUtc)
            .Set(r => r.ReplacedByTokenHash, replacedByHash);

        return _collection.UpdateOneAsync(r => r.TokenHash == tokenHash, update, cancellationToken: cancellationToken);
    }

    public Task RevokeFamilyAsync(string familyId, DateTimeOffset revokedAtUtc, CancellationToken cancellationToken = default)
    {
        var update = Builders<RefreshTokenRecord>.Update.Set(r => r.RevokedAtUtc, revokedAtUtc);
        return _collection.UpdateManyAsync(
            r => r.FamilyId == familyId && r.RevokedAtUtc == null,
            update,
            cancellationToken: cancellationToken);
    }
}
