using Documenta.Infrastructure.Normalization;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Documenta.Infrastructure.Domain;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed record TenantSigningKeyRecord(
    string TenantId,
    string KeyId,
    string Algorithm,             // "ES256"
    string Curve,                 // "P-256"
    string Pkcs8PrivateKeyBase64, // Private key (NEVER exposed via JWKS)
    string X,                     // 32-byte P-256 coordinate, Base64Url (no padding)
    string Y,                     // 32-byte P-256 coordinate, Base64Url (no padding)
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? RetiredAtUtc = null);

public sealed record JsonWebKeyDto(
    string Kty, // "EC"
    string Crv, // "P-256"
    string Use, // "sig"
    string Alg, // "ES256"
    string Kid,
    string X,
    string Y);

public sealed record JsonWebKeySetDto(
    IReadOnlyList<JsonWebKeyDto> Keys);

public interface ITenantSigningKeyStore
{
    Task<TenantSigningKeyRecord> GetOrCreateActiveKeyAsync(string tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<TenantSigningKeyRecord>> GetKeysAsync(string tenantId, CancellationToken ct = default);
    Task<TenantSigningKeyRecord?> GetKeyByIdAsync(string tenantId, string keyId, CancellationToken ct = default);
    Task<TenantSigningKeyRecord> RotateKeyAsync(string tenantId, CancellationToken ct = default);
}

internal static partial class TenantSigningKeyHelpers
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}[a-z0-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex TenantSlugRegex();

    public static string NormalizeAndValidateTenantId(string tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        var normalized = SlugNormalizer.Normalize(tenantId);
        if (!TenantSlugRegex().IsMatch(normalized))
        {
            throw DomainError.Named(
                "invalid-tenant-id",
                "Tenant ID '{0}' must be 2-64 lowercase alphanumeric or hyphen characters.",
                tenantId);
        }

        return normalized;
    }

    public static TenantSigningKeyRecord CreateEs256Key(string normalizedTenantId, DateTimeOffset createdAtUtc)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = ecdsa.ExportSubjectPublicKeyInfo();
        var kid = Convert.ToHexStringLower(SHA256.HashData(spki))[..8];
        var pkcs8 = Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey());
        var ecParams = ecdsa.ExportParameters(includePrivateParameters: false);

        var xBytes = ecParams.Q.X ?? throw new InvalidOperationException("Missing P-256 X coordinate.");
        var yBytes = ecParams.Q.Y ?? throw new InvalidOperationException("Missing P-256 Y coordinate.");
        if (xBytes.Length != 32 || yBytes.Length != 32)
        {
            throw new InvalidOperationException("Expected 32-byte P-256 public key coordinates.");
        }

        return new TenantSigningKeyRecord(
            TenantId: normalizedTenantId,
            KeyId: kid,
            Algorithm: "ES256",
            Curve: "P-256",
            Pkcs8PrivateKeyBase64: pkcs8,
            X: Base64Url.EncodeToString(xBytes),
            Y: Base64Url.EncodeToString(yBytes),
            IsActive: true,
            CreatedAtUtc: createdAtUtc,
            RetiredAtUtc: null);
    }
}

public sealed class InMemoryTenantSigningKeyStore : ITenantSigningKeyStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<TenantSigningKeyRecord>> _keysByTenant = new(StringComparer.Ordinal);

    public Task<TenantSigningKeyRecord> GetOrCreateActiveKeyAsync(string tenantId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);

        lock (_lock)
        {
            if (!_keysByTenant.TryGetValue(normalized, out var list))
            {
                list = [];
                _keysByTenant[normalized] = list;
            }

            var active = list.FirstOrDefault(k => k.IsActive);
            if (active is not null)
            {
                return Task.FromResult(active);
            }

            var created = TenantSigningKeyHelpers.CreateEs256Key(normalized, DateTimeOffset.UtcNow);
            list.Add(created);
            return Task.FromResult(created);
        }
    }

    public Task<IReadOnlyList<TenantSigningKeyRecord>> GetKeysAsync(string tenantId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);

        lock (_lock)
        {
            if (!_keysByTenant.TryGetValue(normalized, out var list))
            {
                return Task.FromResult<IReadOnlyList<TenantSigningKeyRecord>>([]);
            }

            IReadOnlyList<TenantSigningKeyRecord> snapshot = list
                .OrderByDescending(k => k.IsActive)
                .ThenByDescending(k => k.CreatedAtUtc)
                .ToList();
            return Task.FromResult(snapshot);
        }
    }

    public Task<TenantSigningKeyRecord?> GetKeyByIdAsync(string tenantId, string keyId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        if (string.IsNullOrWhiteSpace(keyId))
        {
            return Task.FromResult<TenantSigningKeyRecord?>(null);
        }

        var normalizedKid = keyId.Trim();
        lock (_lock)
        {
            if (!_keysByTenant.TryGetValue(normalized, out var list))
            {
                return Task.FromResult<TenantSigningKeyRecord?>(null);
            }

            return Task.FromResult(list.FirstOrDefault(k => string.Equals(k.KeyId, normalizedKid, StringComparison.Ordinal)));
        }
    }

    public Task<TenantSigningKeyRecord> RotateKeyAsync(string tenantId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var now = DateTimeOffset.UtcNow;

        lock (_lock)
        {
            if (!_keysByTenant.TryGetValue(normalized, out var list))
            {
                list = [];
                _keysByTenant[normalized] = list;
            }

            for (var i = 0; i < list.Count; i++)
            {
                if (list[i].IsActive)
                {
                    list[i] = list[i] with { IsActive = false, RetiredAtUtc = now };
                }
            }

            var next = TenantSigningKeyHelpers.CreateEs256Key(normalized, now);
            list.Add(next);
            return Task.FromResult(next);
        }
    }
}

public sealed class MongoTenantSigningKeyStore(IMongoDatabase database) : ITenantSigningKeyStore
{
    private readonly record struct CachedEntry<T>(T Value, long ExpiresAtTicks);

    private static readonly TimeSpan KeyCacheTtl = TimeSpan.FromSeconds(15);

    private readonly IMongoCollection<TenantSigningKeyDoc> _keys = database.GetCollection<TenantSigningKeyDoc>("gp_signing_keys");
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tenantLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CachedEntry<TenantSigningKeyRecord>> _activeKeyCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CachedEntry<TenantSigningKeyRecord?>> _keyByIdCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CachedEntry<IReadOnlyList<TenantSigningKeyRecord>>> _keysListCache = new(StringComparer.Ordinal);

    [BsonIgnoreExtraElements]
    private sealed class TenantSigningKeyDoc
    {
        [BsonId]
        public ObjectId Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string KeyId { get; set; } = string.Empty;
        public string Algorithm { get; set; } = "ES256";
        public string Curve { get; set; } = "P-256";
        public string Pkcs8PrivateKeyBase64 { get; set; } = string.Empty;
        public string X { get; set; } = string.Empty;
        public string Y { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public DateTimeOffset CreatedAtUtc { get; set; }
        public DateTimeOffset? RetiredAtUtc { get; set; }

        public TenantSigningKeyRecord ToRecord() =>
            new(TenantId, KeyId, Algorithm, Curve, Pkcs8PrivateKeyBase64, X, Y, IsActive, CreatedAtUtc, RetiredAtUtc);

        public static TenantSigningKeyDoc FromRecord(TenantSigningKeyRecord r) =>
            new()
            {
                Id = ObjectId.GenerateNewId(),
                TenantId = r.TenantId,
                KeyId = r.KeyId,
                Algorithm = r.Algorithm,
                Curve = r.Curve,
                Pkcs8PrivateKeyBase64 = r.Pkcs8PrivateKeyBase64,
                X = r.X,
                Y = r.Y,
                IsActive = r.IsActive,
                CreatedAtUtc = r.CreatedAtUtc,
                RetiredAtUtc = r.RetiredAtUtc
            };
    }

    public async Task EnsureIndexesAsync(CancellationToken ct = default)
    {
        await _keys.Indexes.CreateOneAsync(
            new CreateIndexModel<TenantSigningKeyDoc>(
                Builders<TenantSigningKeyDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.KeyId),
                new CreateIndexOptions { Name = "ux_gp_signing_keys_tenant_kid", Unique = true }),
            cancellationToken: ct).ConfigureAwait(false);

        await _keys.Indexes.CreateOneAsync(
            new CreateIndexModel<TenantSigningKeyDoc>(
                Builders<TenantSigningKeyDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.IsActive),
                new CreateIndexOptions { Name = "ix_gp_signing_keys_tenant_active" }),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<TenantSigningKeyRecord> GetOrCreateActiveKeyAsync(string tenantId, CancellationToken ct = default)
    {
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var nowTicks = DateTimeOffset.UtcNow.Ticks;
        if (_activeKeyCache.TryGetValue(normalized, out var cached) && cached.ExpiresAtTicks > nowTicks)
        {
            return cached.Value;
        }

        var existing = await _keys
            .Find(x => x.TenantId == normalized && x.IsActive)
            .SortByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            var record = existing.ToRecord();
            _activeKeyCache[normalized] = new CachedEntry<TenantSigningKeyRecord>(record, nowTicks + KeyCacheTtl.Ticks);
            return record;
        }

        var tenantLock = _tenantLocks.GetOrAdd(normalized, static _ => new SemaphoreSlim(1, 1));
        await tenantLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            existing = await _keys
                .Find(x => x.TenantId == normalized && x.IsActive)
                .SortByDescending(x => x.CreatedAtUtc)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                return existing.ToRecord();
            }

            var created = TenantSigningKeyHelpers.CreateEs256Key(normalized, DateTimeOffset.UtcNow);
            try
            {
                await _keys.InsertOneAsync(TenantSigningKeyDoc.FromRecord(created), cancellationToken: ct)
                    .ConfigureAwait(false);
                return created;
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                var raceWinner = await _keys
                    .Find(x => x.TenantId == normalized && x.IsActive)
                    .SortByDescending(x => x.CreatedAtUtc)
                    .FirstOrDefaultAsync(ct)
                    .ConfigureAwait(false);
                if (raceWinner is not null)
                {
                    return raceWinner.ToRecord();
                }

                throw;
            }
        }
        finally
        {
            tenantLock.Release();
        }
    }

    public async Task<IReadOnlyList<TenantSigningKeyRecord>> GetKeysAsync(string tenantId, CancellationToken ct = default)
    {
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var nowTicks = DateTimeOffset.UtcNow.Ticks;
        if (_keysListCache.TryGetValue(normalized, out var cached) && cached.ExpiresAtTicks > nowTicks)
        {
            return cached.Value;
        }

        var docs = await _keys
            .Find(x => x.TenantId == normalized)
            .SortByDescending(x => x.IsActive)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        IReadOnlyList<TenantSigningKeyRecord> list = docs.Select(d => d.ToRecord()).ToList();
        _keysListCache[normalized] = new CachedEntry<IReadOnlyList<TenantSigningKeyRecord>>(list, nowTicks + KeyCacheTtl.Ticks);
        return list;
    }

    public async Task<TenantSigningKeyRecord?> GetKeyByIdAsync(string tenantId, string keyId, CancellationToken ct = default)
    {
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        if (string.IsNullOrWhiteSpace(keyId))
        {
            return null;
        }

        var normalizedKid = keyId.Trim();
        var cacheKey = $"{normalized}:{normalizedKid}";
        var nowTicks = DateTimeOffset.UtcNow.Ticks;
        if (_keyByIdCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAtTicks > nowTicks)
        {
            return cached.Value;
        }

        var doc = await _keys
            .Find(x => x.TenantId == normalized && x.KeyId == normalizedKid)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        var record = doc?.ToRecord();
        _keyByIdCache[cacheKey] = new CachedEntry<TenantSigningKeyRecord?>(record, nowTicks + KeyCacheTtl.Ticks);
        return record;
    }

    public async Task<TenantSigningKeyRecord> RotateKeyAsync(string tenantId, CancellationToken ct = default)
    {
        var normalized = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var tenantLock = _tenantLocks.GetOrAdd(normalized, static _ => new SemaphoreSlim(1, 1));
        await tenantLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            await _keys.UpdateManyAsync(
                x => x.TenantId == normalized && x.IsActive,
                Builders<TenantSigningKeyDoc>.Update
                    .Set(x => x.IsActive, false)
                    .Set(x => x.RetiredAtUtc, now),
                cancellationToken: ct).ConfigureAwait(false);

            var next = TenantSigningKeyHelpers.CreateEs256Key(normalized, now);
            await _keys.InsertOneAsync(TenantSigningKeyDoc.FromRecord(next), cancellationToken: ct)
                .ConfigureAwait(false);
            InvalidateTenantKeyCaches(normalized);
            return next;
        }
        finally
        {
            tenantLock.Release();
        }
    }

    private void InvalidateTenantKeyCaches(string normalizedTenant)
    {
        _activeKeyCache.TryRemove(normalizedTenant, out _);
        _keysListCache.TryRemove(normalizedTenant, out _);
        var prefix = $"{normalizedTenant}:";
        foreach (var k in _keyByIdCache.Keys)
        {
            if (k.StartsWith(prefix, StringComparison.Ordinal))
            {
                _keyByIdCache.TryRemove(k, out _);
            }
        }
    }
}
