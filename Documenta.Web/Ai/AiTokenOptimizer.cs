using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Normalization;
using Documenta.Infrastructure.Observability;

namespace Documenta.Web.Ai;

public sealed record TenantAiTokenUsageView(
    string TenantId,
    string Period,
    long PromptTokensConsumed,
    long CompletionTokensConsumed,
    long TotalTokensConsumed,
    long EstimatedTokensSaved,
    double TokenReductionRatio,
    long ExternalLlmCalls,
    long TierZeroShortCircuits,
    long Sha256CacheHits,
    long BudgetFallbacks,
    long MonthlyTokenBudget,
    bool IsBudgetExceeded);

public sealed record ParsedLlmTokenUsage(int PromptTokens, int CompletionTokens);

/// <summary>
/// Central runtime token-expenditure optimizer for BYOAI document pre-verification:
/// 1) SHA-256 content-hash deduplication cache across re-uploads and shared company certificates,
/// 2) Per-tenant monthly token ledger + configurable monthly token budget circuit breaker,
/// 3) Provider-native token usage parsing & baseline multimodal savings estimation.
/// </summary>
public sealed class AiTokenOptimizer
{
    private const int MaxCacheEntries = 2048;

    private sealed record CacheKey(string TenantId, string ProviderTag, string RuleCode, string Sha256Hex);

    private sealed record CachedExtraction(
        string Provider,
        string? PolicyNumber,
        string? TaxId,
        DateTimeOffset? ExpiresAtUtc,
        IReadOnlyList<string> Keywords,
        double ConfidenceScore,
        string Summary,
        DateTimeOffset CachedAtUtc);

    private sealed class MonthlyBucket
    {
        public long PromptTokens;
        public long CompletionTokens;
        public long SavedTokens;
        public long ExternalCalls;
        public long TierZeroHits;
        public long CacheHits;
        public long BudgetFallbacks;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<CacheKey, CachedExtraction> _cache = [];
    private readonly Dictionary<(string TenantId, string Period), MonthlyBucket> _usage = [];

    public static string ResolveSha256Hex(DocumentPreVerificationRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.ContentSha256Hex))
        {
            return request.ContentSha256Hex.Trim().ToLowerInvariant();
        }

        if (request.ContentBytes.Length == 0)
        {
            return string.Empty;
        }

        return Convert.ToHexStringLower(SHA256.HashData(request.ContentBytes));
    }

    /// <summary>
    /// Estimates the baseline input + output token cost of sending a raw unoptimized document
    /// (e.g., full 6-page 16 KB text or raw multi-page binary PDF/image payload + verbose system prompt).
    /// </summary>
    public static int EstimateUnoptimizedBaselineTokens(byte[] bytes, string? contentType)
    {
        const int basePromptAndOutputOverhead = 360;
        if (bytes.Length == 0)
        {
            return basePromptAndOutputOverhead;
        }

        if (PdfTextExtractor.IsImageContentType(contentType))
        {
            // Vision tile tokenization typically starts around 765–1,100 tokens per image
            return basePromptAndOutputOverhead + Math.Clamp(bytes.Length / 350, 765, 2200);
        }

        if (PdfTextExtractor.IsPdf(bytes, contentType))
        {
            // Full 6-page 16KB text or raw multimodal PDF pages consume ~320 tokens/page or ~1 token per 3.5 bytes
            var rawText = PdfTextExtractor.ExtractText(bytes, contentType, maxChars: 16384);
            var textTokens = rawText.Length / 4;
            var pdfBinaryPageEstimate = Math.Clamp(bytes.Length / 18, 250, 6500);
            return basePromptAndOutputOverhead + Math.Max(textTokens, pdfBinaryPageEstimate);
        }

        return basePromptAndOutputOverhead + Math.Clamp(bytes.Length / 4, 80, 4500);
    }

    public static int EstimatePromptTokensFromChars(int charCount) =>
        Math.Max(1, (charCount + 3) / 4);

    public bool TryGetCached(
        DocumentPreVerificationRequest request,
        string providerKey,
        string sha256Hex,
        TimeSpan ttl,
        out DocumentPreVerificationResult? cachedResult)
    {
        cachedResult = null;
        if (string.IsNullOrWhiteSpace(sha256Hex))
        {
            return false;
        }

        var normTenant = SlugNormalizer.Normalize(request.TenantId);
        var key = new CacheKey(normTenant, providerKey, request.RuleCode.Trim().ToUpperInvariant(), sha256Hex);
        var now = DateTimeOffset.UtcNow;

        CachedExtraction? hit;
        lock (_lock)
        {
            if (!_cache.TryGetValue(key, out hit))
            {
                return false;
            }

            if (now - hit.CachedAtUtc > ttl)
            {
                _cache.Remove(key);
                return false;
            }
        }

        var mismatches = LocalHeuristicPreVerifier.ComputeMismatches(request, hit.PolicyNumber, hit.ExpiresAtUtc);
        var saved = EstimateUnoptimizedBaselineTokens(request.ContentBytes, request.ContentType);

        RecordSavedTokens(normTenant, saved, strategy: "sha256-cache", now);

        cachedResult = new DocumentPreVerificationResult(
            CredentialId: request.CredentialId,
            TenantId: normTenant,
            Provider: hit.Provider,
            ExtractedPolicyNumber: hit.PolicyNumber,
            ExtractedTaxId: hit.TaxId,
            ExtractedExpiresAtUtc: hit.ExpiresAtUtc,
            DetectedKeywords: hit.Keywords,
            ConfidenceScore: hit.ConfidenceScore,
            Mismatches: mismatches,
            Summary: hit.Summary,
            AnalyzedAtUtc: now,
            PromptTokens: 0,
            CompletionTokens: 0,
            EstimatedTokensSaved: saved,
            OptimizationApplied: "sha256-cache");
        return true;
    }

    public void StoreInCache(
        DocumentPreVerificationRequest request,
        string providerKey,
        string sha256Hex,
        DocumentPreVerificationResult result)
    {
        if (string.IsNullOrWhiteSpace(sha256Hex))
        {
            return;
        }

        var normTenant = SlugNormalizer.Normalize(request.TenantId);
        var key = new CacheKey(normTenant, providerKey, request.RuleCode.Trim().ToUpperInvariant(), sha256Hex);
        var entry = new CachedExtraction(
            result.Provider,
            result.ExtractedPolicyNumber,
            result.ExtractedTaxId,
            result.ExtractedExpiresAtUtc,
            result.DetectedKeywords,
            result.ConfidenceScore,
            result.Summary,
            DateTimeOffset.UtcNow);

        lock (_lock)
        {
            if (_cache.Count >= MaxCacheEntries && !_cache.ContainsKey(key))
            {
                var oldest = _cache.OrderBy(kv => kv.Value.CachedAtUtc).First().Key;
                _cache.Remove(oldest);
            }

            _cache[key] = entry;
        }
    }

    public void InvalidateTenantCache(string tenantId)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            var keys = _cache.Keys
                .Where(k => string.Equals(k.TenantId, normTenant, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var key in keys)
            {
                _cache.Remove(key);
            }
        }
    }

    public bool IsOverMonthlyBudget(string tenantId, long monthlyTokenBudget, DateTimeOffset? nowUtc = null)
    {
        if (monthlyTokenBudget <= 0)
        {
            return false;
        }

        var normTenant = SlugNormalizer.Normalize(tenantId);
        var period = FormatPeriod(nowUtc ?? DateTimeOffset.UtcNow);
        lock (_lock)
        {
            return _usage.TryGetValue((normTenant, period), out var b)
                && (b.PromptTokens + b.CompletionTokens) >= monthlyTokenBudget;
        }
    }

    public void RecordExternalUsage(
        string tenantId,
        string provider,
        int promptTokens,
        int completionTokens,
        int savedTokens,
        string? savingsStrategy = null,
        DateTimeOffset? nowUtc = null)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var period = FormatPeriod(nowUtc ?? DateTimeOffset.UtcNow);

        lock (_lock)
        {
            var bucket = GetOrCreateBucket(normTenant, period);
            bucket.PromptTokens += Math.Max(0, promptTokens);
            bucket.CompletionTokens += Math.Max(0, completionTokens);
            bucket.SavedTokens += Math.Max(0, savedTokens);
            bucket.ExternalCalls++;
        }

        if (promptTokens > 0)
        {
            DocumentaTelemetry.AiTokensConsumed.Add(
                promptTokens,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("provider", provider),
                new KeyValuePair<string, object?>("kind", "prompt"));
        }

        if (completionTokens > 0)
        {
            DocumentaTelemetry.AiTokensConsumed.Add(
                completionTokens,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("provider", provider),
                new KeyValuePair<string, object?>("kind", "completion"));
        }

        if (savedTokens > 0)
        {
            DocumentaTelemetry.AiTokensSaved.Add(
                savedTokens,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("strategy", savingsStrategy ?? "pdf-text-compact"));
        }
    }

    public void RecordSavedTokens(string tenantId, int savedTokens, string strategy, DateTimeOffset? nowUtc = null)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var period = FormatPeriod(nowUtc ?? DateTimeOffset.UtcNow);

        lock (_lock)
        {
            var bucket = GetOrCreateBucket(normTenant, period);
            bucket.SavedTokens += Math.Max(0, savedTokens);
            switch (strategy)
            {
                case "tier0-local":
                    bucket.TierZeroHits++;
                    break;
                case "sha256-cache":
                    bucket.CacheHits++;
                    break;
                case "budget-fallback":
                    bucket.BudgetFallbacks++;
                    break;
            }
        }

        if (savedTokens > 0)
        {
            DocumentaTelemetry.AiTokensSaved.Add(
                savedTokens,
                new KeyValuePair<string, object?>("tenant_id", normTenant),
                new KeyValuePair<string, object?>("strategy", strategy));
        }
    }

    public TenantAiTokenUsageView GetMonthlyUsage(
        string tenantId,
        long configuredMonthlyBudget,
        string? period = null)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var targetPeriod = string.IsNullOrWhiteSpace(period)
            ? FormatPeriod(DateTimeOffset.UtcNow)
            : period.Trim();

        long prompt = 0, completion = 0, saved = 0, calls = 0, tier0 = 0, cache = 0, budget = 0;
        lock (_lock)
        {
            if (_usage.TryGetValue((normTenant, targetPeriod), out var b))
            {
                prompt = b.PromptTokens;
                completion = b.CompletionTokens;
                saved = b.SavedTokens;
                calls = b.ExternalCalls;
                tier0 = b.TierZeroHits;
                cache = b.CacheHits;
                budget = b.BudgetFallbacks;
            }
        }

        var consumed = prompt + completion;
        var wouldHaveConsumed = consumed + saved;
        var ratio = wouldHaveConsumed > 0 ? Math.Round((double)saved / wouldHaveConsumed, 4) : 0.0;
        var exceeded = configuredMonthlyBudget > 0 && consumed >= configuredMonthlyBudget;

        return new TenantAiTokenUsageView(
            normTenant,
            targetPeriod,
            prompt,
            completion,
            consumed,
            saved,
            ratio,
            calls,
            tier0,
            cache,
            budget,
            configuredMonthlyBudget,
            exceeded);
    }

    public static ParsedLlmTokenUsage ParseOpenAiOrOllamaUsage(JsonElement root, int fallbackPromptChars, int fallbackCompletionChars)
    {
        if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            var p = TryGetInt(u, "prompt_tokens") ?? EstimatePromptTokensFromChars(fallbackPromptChars);
            var c = TryGetInt(u, "completion_tokens") ?? EstimatePromptTokensFromChars(fallbackCompletionChars);
            return new ParsedLlmTokenUsage(p, c);
        }

        if (root.TryGetProperty("prompt_eval_count", out _) || root.TryGetProperty("eval_count", out _))
        {
            var p = TryGetInt(root, "prompt_eval_count") ?? EstimatePromptTokensFromChars(fallbackPromptChars);
            var c = TryGetInt(root, "eval_count") ?? EstimatePromptTokensFromChars(fallbackCompletionChars);
            return new ParsedLlmTokenUsage(p, c);
        }

        return new ParsedLlmTokenUsage(
            EstimatePromptTokensFromChars(fallbackPromptChars),
            EstimatePromptTokensFromChars(fallbackCompletionChars));
    }

    public static ParsedLlmTokenUsage ParseGeminiUsage(JsonElement root, int fallbackPromptChars, int fallbackCompletionChars)
    {
        if (root.TryGetProperty("usageMetadata", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            var p = TryGetInt(u, "promptTokenCount") ?? EstimatePromptTokensFromChars(fallbackPromptChars);
            var c = TryGetInt(u, "candidatesTokenCount") ?? EstimatePromptTokensFromChars(fallbackCompletionChars);
            return new ParsedLlmTokenUsage(p, c);
        }

        return new ParsedLlmTokenUsage(
            EstimatePromptTokensFromChars(fallbackPromptChars),
            EstimatePromptTokensFromChars(fallbackCompletionChars));
    }

    public static ParsedLlmTokenUsage ParseAnthropicUsage(JsonElement root, int fallbackPromptChars, int fallbackCompletionChars)
    {
        if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            var p = TryGetInt(u, "input_tokens") ?? EstimatePromptTokensFromChars(fallbackPromptChars);
            var c = TryGetInt(u, "output_tokens") ?? EstimatePromptTokensFromChars(fallbackCompletionChars);
            return new ParsedLlmTokenUsage(p, c);
        }

        return new ParsedLlmTokenUsage(
            EstimatePromptTokensFromChars(fallbackPromptChars),
            EstimatePromptTokensFromChars(fallbackCompletionChars));
    }

    private MonthlyBucket GetOrCreateBucket(string normTenant, string period)
    {
        if (!_usage.TryGetValue((normTenant, period), out var bucket))
        {
            bucket = new MonthlyBucket();
            _usage[(normTenant, period)] = bucket;
        }

        return bucket;
    }

    private static string FormatPeriod(DateTimeOffset utc) =>
        utc.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static int? TryGetInt(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val)
            ? val
            : null;
}
