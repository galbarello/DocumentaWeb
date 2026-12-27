using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Domain.GatePass;

public sealed record ConsentRecordView(
    string TenantId,
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string NoticeVersion,
    string Channel,
    string ActorId,
    DateTimeOffset ConsentedAtUtc);

public sealed record TenantRetentionPolicy(
    string TenantId,
    int DefaultEvidenceRetentionDays = 1825,
    int InactiveWorkerAutoShredDays = 3650,
    DateTimeOffset? UpdatedAtUtc = null,
    string UpdatedByActorId = "system");

public interface ISubjectPiiKeyStore
{
    Task<byte[]> GetOrCreateKeyAsync(string tenantId, string subjectId, CancellationToken ct = default);
    Task<byte[]?> GetKeyAsync(string tenantId, string subjectId, CancellationToken ct = default);
    Task<bool> DeleteKeyAsync(string tenantId, string subjectId, CancellationToken ct = default);
}

public interface IConsentRecordStore
{
    Task RecordAsync(ConsentRecordView record, CancellationToken ct = default);
    Task<IReadOnlyList<ConsentRecordView>> ListByTenantAsync(string tenantId, CancellationToken ct = default);
}

public interface ITenantRetentionPolicyStore
{
    Task<TenantRetentionPolicy> GetAsync(string tenantId, CancellationToken ct = default);
    Task UpsertAsync(TenantRetentionPolicy policy, CancellationToken ct = default);
}

/// <summary>
/// Per-subject AES-256-GCM envelope sealing for PII fields so Right-to-Erasure
/// (<c>LGPD</c> / <c>Ley 25.326</c> / <c>Ley 21.719</c>) shreds the key without mutating SHA-256 event streams.
/// </summary>
public static class SubjectPiiCrypto
{
    public const string RedactedMarker = "[REDACTED-ERASURE]";
    private const string Prefix = "enc:v1:";

    public static string Seal(byte[] dek32, string plaintext)
    {
        ArgumentNullException.ThrowIfNull(dek32);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext ?? string.Empty);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(dek32, 16);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        var combined = new byte[nonce.Length + tag.Length + cipher.Length];
        nonce.CopyTo(combined, 0);
        tag.CopyTo(combined, 12);
        cipher.CopyTo(combined, 28);
        return Prefix + Convert.ToBase64String(combined);
    }

    public static string TryUnseal(byte[]? dek32, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return value;
        }

        if (dek32 is null || dek32.Length != 32)
        {
            return RedactedMarker;
        }

        try
        {
            var raw = Convert.FromBase64String(value[Prefix.Length..]);
            if (raw.Length < 28)
            {
                return RedactedMarker;
            }

            var nonce = raw.AsSpan(0, 12);
            var tag = raw.AsSpan(12, 16);
            var cipher = raw.AsSpan(28);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(dek32, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            return RedactedMarker;
        }
        catch (FormatException)
        {
            return RedactedMarker;
        }
    }
}

public sealed class InMemorySubjectPiiKeyStore : ISubjectPiiKeyStore
{
    private readonly ConcurrentDictionary<string, byte[]> _keys = new(StringComparer.OrdinalIgnoreCase);

    private static string Key(string tenantId, string subjectId) =>
        $"{SlugNormalizer.Normalize(tenantId)}:{subjectId.Trim()}";

    public Task<byte[]> GetOrCreateKeyAsync(string tenantId, string subjectId, CancellationToken ct = default)
    {
        var k = _keys.GetOrAdd(Key(tenantId, subjectId), _ => RandomNumberGenerator.GetBytes(32));
        return Task.FromResult(k);
    }

    public Task<byte[]?> GetKeyAsync(string tenantId, string subjectId, CancellationToken ct = default) =>
        Task.FromResult(_keys.TryGetValue(Key(tenantId, subjectId), out var k) ? k : null);

    public Task<bool> DeleteKeyAsync(string tenantId, string subjectId, CancellationToken ct = default) =>
        Task.FromResult(_keys.TryRemove(Key(tenantId, subjectId), out _));
}

public sealed class InMemoryConsentRecordStore : IConsentRecordStore
{
    private readonly ConcurrentDictionary<string, List<ConsentRecordView>> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public Task RecordAsync(ConsentRecordView record, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(record.TenantId);
        lock (_lock)
        {
            var list = _records.GetOrAdd(norm, _ => []);
            list.Add(record with { TenantId = norm });
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ConsentRecordView>> ListByTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<ConsentRecordView>>(
                _records.TryGetValue(norm, out var list) ? list.ToList() : []);
        }
    }
}

public sealed class InMemoryTenantRetentionPolicyStore : ITenantRetentionPolicyStore
{
    private readonly ConcurrentDictionary<string, TenantRetentionPolicy> _policies = new(StringComparer.OrdinalIgnoreCase);

    public Task<TenantRetentionPolicy> GetAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        return Task.FromResult(_policies.TryGetValue(norm, out var p) ? p : new TenantRetentionPolicy(norm));
    }

    public Task UpsertAsync(TenantRetentionPolicy policy, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(policy.TenantId);
        _policies[norm] = policy with { TenantId = norm };
        return Task.CompletedTask;
    }
}
