using Documenta.Infrastructure.Normalization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public enum AiProviderKind
{
    Local = 0,
    Ollama = 1,
    OpenAiCompatible = 2,
    AzureOpenAi = 3,
    Gemini = 4,
    Anthropic = 5
}

public sealed record TenantAiProviderConfig(
    string TenantId,
    AiProviderKind Provider,
    string? Endpoint,
    string? Model,
    string? EncryptedApiKey,
    string? ApiKeyHint,
    string? AzureDeployment,
    string? AzureApiVersion,
    int TimeoutSeconds,
    bool AllowVision,
    string? CustomInstructions,
    string UpdatedByActorId,
    string UpdatedByDisplayName,
    DateTimeOffset UpdatedAtUtc,
    long MonthlyTokenBudget = 0);

/// <summary>
/// Safe API/UI projection of tenant AI configuration — never exposes raw or encrypted API keys.
/// </summary>
public sealed record TenantAiProviderConfigView(
    string TenantId,
    AiProviderKind Provider,
    string? Endpoint,
    string? Model,
    bool HasApiKey,
    string? ApiKeyHint,
    string? AzureDeployment,
    string? AzureApiVersion,
    int TimeoutSeconds,
    bool AllowVision,
    string? CustomInstructions,
    bool IsTenantOverride,
    bool PlatformAirGapLocked,
    string? UpdatedByDisplayName,
    DateTimeOffset? UpdatedAtUtc,
    long MonthlyTokenBudget = 0);

public interface ITenantAiConfigStore
{
    Task<TenantAiProviderConfig?> GetAsync(string tenantId, CancellationToken ct = default);
    Task SaveAsync(TenantAiProviderConfig config, CancellationToken ct = default);
    Task<bool> DeleteAsync(string tenantId, CancellationToken ct = default);
}

public sealed class InMemoryTenantAiConfigStore : ITenantAiConfigStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, TenantAiProviderConfig> _configs = new(StringComparer.OrdinalIgnoreCase);

    public Task<TenantAiProviderConfig?> GetAsync(string tenantId, CancellationToken ct = default)
    {
        var key = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            return Task.FromResult(_configs.TryGetValue(key, out var cfg) ? cfg : null);
        }
    }

    public Task SaveAsync(TenantAiProviderConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var norm = config with { TenantId = SlugNormalizer.Normalize(config.TenantId) };
        lock (_lock)
        {
            _configs[norm.TenantId] = norm;
        }
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string tenantId, CancellationToken ct = default)
    {
        var key = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            return Task.FromResult(_configs.Remove(key));
        }
    }
}

public sealed class MongoTenantAiConfigStore(IMongoDatabase database) : ITenantAiConfigStore
{
    private readonly IMongoCollection<AiConfigDoc> _collection = database.GetCollection<AiConfigDoc>("gp_ai_configs");

    [BsonIgnoreExtraElements]
    private sealed class AiConfigDoc
    {
        [BsonId]
        public string TenantId { get; set; } = string.Empty;
        public AiProviderKind Provider { get; set; }
        public string? Endpoint { get; set; }
        public string? Model { get; set; }
        public string? EncryptedApiKey { get; set; }
        public string? ApiKeyHint { get; set; }
        public string? AzureDeployment { get; set; }
        public string? AzureApiVersion { get; set; }
        public int TimeoutSeconds { get; set; } = 30;
        public bool AllowVision { get; set; } = true;
        public string? CustomInstructions { get; set; }
        public string UpdatedByActorId { get; set; } = string.Empty;
        public string UpdatedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAtUtc { get; set; }
        public long MonthlyTokenBudget { get; set; }

        public TenantAiProviderConfig ToModel() =>
            new(
                TenantId,
                Provider,
                Endpoint,
                Model,
                EncryptedApiKey,
                ApiKeyHint,
                AzureDeployment,
                AzureApiVersion,
                TimeoutSeconds,
                AllowVision,
                CustomInstructions,
                UpdatedByActorId,
                UpdatedByDisplayName,
                UpdatedAtUtc,
                MonthlyTokenBudget);
    }

    public async Task EnsureIndexesAsync(CancellationToken ct = default)
    {
        await _collection.Indexes.CreateOneAsync(
            new CreateIndexModel<AiConfigDoc>(
                Builders<AiConfigDoc>.IndexKeys.Descending(x => x.UpdatedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_ai_configs_updated" }),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<TenantAiProviderConfig?> GetAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var doc = await _collection.Find(x => x.TenantId == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToModel();
    }

    public async Task SaveAsync(TenantAiProviderConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var norm = SlugNormalizer.Normalize(config.TenantId);
        var doc = new AiConfigDoc
        {
            TenantId = norm,
            Provider = config.Provider,
            Endpoint = config.Endpoint,
            Model = config.Model,
            EncryptedApiKey = config.EncryptedApiKey,
            ApiKeyHint = config.ApiKeyHint,
            AzureDeployment = config.AzureDeployment,
            AzureApiVersion = config.AzureApiVersion,
            TimeoutSeconds = config.TimeoutSeconds,
            AllowVision = config.AllowVision,
            CustomInstructions = config.CustomInstructions,
            UpdatedByActorId = config.UpdatedByActorId,
            UpdatedByDisplayName = config.UpdatedByDisplayName,
            UpdatedAtUtc = config.UpdatedAtUtc,
            MonthlyTokenBudget = config.MonthlyTokenBudget
        };

        await _collection.ReplaceOneAsync(
            x => x.TenantId == norm,
            doc,
            new ReplaceOptions { IsUpsert = true },
            ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var res = await _collection.DeleteOneAsync(x => x.TenantId == norm, ct).ConfigureAwait(false);
        return res.DeletedCount > 0;
    }
}
