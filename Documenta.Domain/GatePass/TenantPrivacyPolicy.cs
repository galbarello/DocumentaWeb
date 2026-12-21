using Documenta.Infrastructure.Normalization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

/// <summary>
/// Per-tenant data privacy policy enforcing LATAM statutory PII boundaries
/// (Argentina Ley 25.326, Chile Ley 21.719, Brazil LGPD) for WhatsApp media ingestion.
/// </summary>
public sealed record TenantPrivacyPolicy(
    string TenantId,
    bool WhatsAppLinkOnlyForSensitivePii,
    bool BlockAllWhatsAppMedia,
    IReadOnlyList<string> SensitiveRulePatterns,
    DateTimeOffset UpdatedAtUtc,
    string UpdatedByActorId)
{
    public static readonly IReadOnlyList<string> DefaultSensitiveRulePatterns =
    [
        "EMO",
        "MED",
        "F931",
        "F.931",
        "F30-1",
        "PAYROLL",
        "LIQUIDACION",
        "S-2220",
        "PLAME"
    ];

    public static TenantPrivacyPolicy CreateDefault(string tenantId) => new(
        TenantId: SlugNormalizer.Normalize(tenantId),
        WhatsAppLinkOnlyForSensitivePii: false,
        BlockAllWhatsAppMedia: false,
        SensitiveRulePatterns: DefaultSensitiveRulePatterns,
        UpdatedAtUtc: DateTimeOffset.UnixEpoch,
        UpdatedByActorId: "system");

    public bool MatchesSensitivePii(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var patterns = SensitiveRulePatterns.Count > 0 ? SensitiveRulePatterns : DefaultSensitiveRulePatterns;
        foreach (var p in patterns)
        {
            if (!string.IsNullOrWhiteSpace(p) && text.Contains(p.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

public interface ITenantPrivacyPolicyStore
{
    Task<TenantPrivacyPolicy> GetOrDefaultAsync(string tenantId, CancellationToken ct = default);

    Task UpsertAsync(TenantPrivacyPolicy policy, CancellationToken ct = default);
}

public sealed class InMemoryTenantPrivacyPolicyStore : ITenantPrivacyPolicyStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, TenantPrivacyPolicy> _policies = new(StringComparer.OrdinalIgnoreCase);

    public Task<TenantPrivacyPolicy> GetOrDefaultAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            return Task.FromResult(_policies.TryGetValue(norm, out var p) ? p : TenantPrivacyPolicy.CreateDefault(norm));
        }
    }

    public Task UpsertAsync(TenantPrivacyPolicy policy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var norm = SlugNormalizer.Normalize(policy.TenantId);
        lock (_lock)
        {
            _policies[norm] = policy with { TenantId = norm };
        }

        return Task.CompletedTask;
    }
}

public sealed class MongoTenantPrivacyPolicyStore(IMongoDatabase database) : ITenantPrivacyPolicyStore
{
    private readonly IMongoCollection<PrivacyPolicyDoc> _collection =
        database.GetCollection<PrivacyPolicyDoc>("gp_privacy_policies");

    [BsonIgnoreExtraElements]
    private sealed class PrivacyPolicyDoc
    {
        [BsonId]
        public string TenantId { get; set; } = string.Empty;
        public bool WhatsAppLinkOnlyForSensitivePii { get; set; }
        public bool BlockAllWhatsAppMedia { get; set; }
        public List<string> SensitiveRulePatterns { get; set; } = [];
        public DateTime UpdatedAtUtc { get; set; }
        public string UpdatedByActorId { get; set; } = string.Empty;
    }

    public async Task<TenantPrivacyPolicy> GetOrDefaultAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var doc = await _collection.Find(d => d.TenantId == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (doc is null)
        {
            return TenantPrivacyPolicy.CreateDefault(norm);
        }

        return new TenantPrivacyPolicy(
            TenantId: doc.TenantId,
            WhatsAppLinkOnlyForSensitivePii: doc.WhatsAppLinkOnlyForSensitivePii,
            BlockAllWhatsAppMedia: doc.BlockAllWhatsAppMedia,
            SensitiveRulePatterns: doc.SensitiveRulePatterns.Count > 0
                ? doc.SensitiveRulePatterns
                : TenantPrivacyPolicy.DefaultSensitiveRulePatterns,
            UpdatedAtUtc: new DateTimeOffset(DateTime.SpecifyKind(doc.UpdatedAtUtc, DateTimeKind.Utc)),
            UpdatedByActorId: doc.UpdatedByActorId);
    }

    public async Task UpsertAsync(TenantPrivacyPolicy policy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var norm = SlugNormalizer.Normalize(policy.TenantId);
        var doc = new PrivacyPolicyDoc
        {
            TenantId = norm,
            WhatsAppLinkOnlyForSensitivePii = policy.WhatsAppLinkOnlyForSensitivePii,
            BlockAllWhatsAppMedia = policy.BlockAllWhatsAppMedia,
            SensitiveRulePatterns = policy.SensitiveRulePatterns.Count > 0
                ? policy.SensitiveRulePatterns.ToList()
                : TenantPrivacyPolicy.DefaultSensitiveRulePatterns.ToList(),
            UpdatedAtUtc = policy.UpdatedAtUtc.UtcDateTime,
            UpdatedByActorId = policy.UpdatedByActorId
        };
        await _collection.ReplaceOneAsync(d => d.TenantId == norm, doc, new ReplaceOptions { IsUpsert = true }, ct).ConfigureAwait(false);
    }
}
