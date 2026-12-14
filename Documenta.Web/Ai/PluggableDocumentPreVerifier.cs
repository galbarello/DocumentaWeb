using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Normalization;
using Documenta.Infrastructure.Observability;

namespace Documenta.Web.Ai;

public sealed partial class PluggableDocumentPreVerifier(
    AiPreVerificationOptions platformOptions,
    TenantAiConfigService configService,
    LocalHeuristicPreVerifier localFallback,
    IHttpClientFactory httpClientFactory,
    ILogger<PluggableDocumentPreVerifier> logger,
    AiTokenOptimizer? tokenOptimizer = null) : IDocumentPreVerifier
{
    private readonly AiTokenOptimizer _optimizer = tokenOptimizer ?? new AiTokenOptimizer();

    private const string BaseExtractionPrompt =
        "Extract compliance fields from this contractor document (EN/ES/PT-BR). "
        + "Reply ONLY with JSON: {\"policyNumber\":string|null,\"taxId\":string|null,\"expiresAtUtc\":\"YYYY-MM-DD\"|null,"
        + "\"keywords\":string[],\"confidenceScore\":number,\"summary\":string}. "
        + "Match policy/folio (POL/ART/F931/F30/REPSE/Póliza/Apólice), tax ID (CUIT/RUT/CNPJ/CPF/RFC/NIT/RUC/EIN), "
        + "and expiry (Valid Until/Vencimiento/Vigencia/Validade). Use null if absent; never invent values.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly object OllamaJsonSchema = new
    {
        type = "object",
        properties = new
        {
            policyNumber = new { type = new[] { "string", "null" } },
            taxId = new { type = new[] { "string", "null" } },
            expiresAtUtc = new { type = new[] { "string", "null" } },
            keywords = new { type = "array", items = new { type = "string" } },
            confidenceScore = new { type = "number" },
            summary = new { type = "string" }
        },
        required = new[] { "policyNumber", "taxId", "expiresAtUtc", "keywords", "confidenceScore", "summary" }
    };

    public AiTokenOptimizer TokenOptimizer => _optimizer;

    public async Task<DocumentPreVerificationResult> AnalyzeAsync(
        DocumentPreVerificationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sw = Stopwatch.StartNew();
        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("gatepass.ai.preverify");
        activity?.SetTag("tenant.id", request.TenantId);
        activity?.SetTag("credential.id", request.CredentialId.ToString());

        var settings = await configService.ResolveEffectiveAsync(request.TenantId, ct).ConfigureAwait(false);
        var resolvedModel = settings.Model ?? TenantAiConfigService.DefaultModelFor(settings.Provider);
        var providerKey = $"{settings.Provider}:{resolvedModel}";
        activity?.SetTag("ai.provider", settings.Provider.ToString());
        activity?.SetTag("ai.model", resolvedModel);

        if (!CanInvokeExternalProvider(settings))
        {
            var localRes = await AnalyzeLocallyWithPdfTextAsync(request, ct).ConfigureAwait(false);
            RecordTelemetry(request.TenantId, settings.Provider.ToString(), usedFallback: false, localRes.Mismatches.Count, sw.Elapsed.TotalMilliseconds, activity);
            return localRes;
        }

        var sha256Hex = AiTokenOptimizer.ResolveSha256Hex(request);
        var preFlight = await TryOptimizeBeforeExternalCallAsync(request, settings, providerKey, sha256Hex, ct).ConfigureAwait(false);
        if (preFlight is not null)
        {
            activity?.SetTag("ai.optimization", preFlight.OptimizationApplied);
            RecordTelemetry(request.TenantId, preFlight.Provider, usedFallback: false, preFlight.Mismatches.Count, sw.Elapsed.TotalMilliseconds, activity);
            return preFlight;
        }

        try
        {
            AiEndpointSecurityGuard.ValidateProviderAndEndpoint(settings.Provider, settings.Endpoint, platformOptions);
            var result = await DispatchExternalAsync(request, settings, ct).ConfigureAwait(false);
            if (platformOptions.EnableSha256ContentCache)
            {
                _optimizer.StoreInCache(request, providerKey, sha256Hex, result);
            }

            activity?.SetTag("ai.optimization", result.OptimizationApplied);
            RecordTelemetry(request.TenantId, settings.Provider.ToString(), usedFallback: false, result.Mismatches.Count, sw.Elapsed.TotalMilliseconds, activity);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "BYOAI pre-verification provider '{Provider}' failed for tenant '{TenantId}' credential {CredentialId}; falling back to local air-gap extractor.",
                settings.Provider,
                request.TenantId,
                request.CredentialId);

            var fallbackRes = await AnalyzeLocallyWithPdfTextAsync(request, ct).ConfigureAwait(false);
            RecordTelemetry(request.TenantId, settings.Provider.ToString(), usedFallback: true, fallbackRes.Mismatches.Count, sw.Elapsed.TotalMilliseconds, activity);
            return fallbackRes;
        }
    }

    private async Task<DocumentPreVerificationResult?> TryOptimizeBeforeExternalCallAsync(
        DocumentPreVerificationRequest request,
        EffectiveAiSettings settings,
        string providerKey,
        string sha256Hex,
        CancellationToken ct)
    {
        // 1. SHA-256 content-hash deduplication cache (0 LLM tokens)
        if (platformOptions.EnableSha256ContentCache)
        {
            var ttl = TimeSpan.FromDays(Math.Clamp(platformOptions.CacheTtlDays, 1, 365));
            if (_optimizer.TryGetCached(request, providerKey, sha256Hex, ttl, out var cached) && cached is not null)
            {
                return cached;
            }
        }

        var baselineTokens = AiTokenOptimizer.EstimateUnoptimizedBaselineTokens(request.ContentBytes, request.ContentType);

        // 2. Tier-0 deterministic local heuristic + LATAM validator short-circuit on clean digital text PDFs (0 LLM tokens)
        if (platformOptions.EnableLocalTierZeroShortCircuit
            && request.ContentBytes.Length > 0
            && !PdfTextExtractor.IsImageContentType(request.ContentType))
        {
            var localCandidate = await AnalyzeLocallyWithPdfTextAsync(request, ct).ConfigureAwait(false);
            if (QualifiesForTierZeroShortCircuit(request, localCandidate))
            {
                _optimizer.RecordSavedTokens(request.TenantId, baselineTokens, strategy: "tier0-local");
                return localCandidate with
                {
                    EstimatedTokensSaved = baselineTokens,
                    OptimizationApplied = "tier0-local"
                };
            }
        }

        // 3. Per-tenant monthly token budget circuit breaker (graceful local fallback when quota reached)
        if (_optimizer.IsOverMonthlyBudget(request.TenantId, settings.MonthlyTokenBudget))
        {
            var budgetFallback = await AnalyzeLocallyWithPdfTextAsync(request, ct).ConfigureAwait(false);
            _optimizer.RecordSavedTokens(request.TenantId, baselineTokens, strategy: "budget-fallback");
            return budgetFallback with
            {
                EstimatedTokensSaved = baselineTokens,
                OptimizationApplied = "budget-fallback"
            };
        }

        return null;
    }

    private bool QualifiesForTierZeroShortCircuit(
        DocumentPreVerificationRequest request,
        DocumentPreVerificationResult localCandidate)
    {
        var threshold = Math.Clamp(platformOptions.LocalShortCircuitConfidenceThreshold, 0.50, 0.99);
        if (localCandidate.ConfidenceScore < threshold || localCandidate.Mismatches.Count > 0)
        {
            return false;
        }

        var hasIdentifier = !string.IsNullOrWhiteSpace(localCandidate.ExtractedPolicyNumber)
            || !string.IsNullOrWhiteSpace(localCandidate.ExtractedTaxId);
        var satisfiesDeclaredExpiry = request.SubmittedExpiresAtUtc is null
            || localCandidate.ExtractedExpiresAtUtc is not null;

        return hasIdentifier && satisfiesDeclaredExpiry;
    }

    public async Task<AiConnectionTestResult> TestConnectionAsync(
        string tenantId,
        CancellationToken ct = default)
    {
        var settings = await configService.ResolveEffectiveAsync(tenantId, ct).ConfigureAwait(false);
        var model = settings.Model ?? TenantAiConfigService.DefaultModelFor(settings.Provider);
        var sw = Stopwatch.StartNew();

        var sampleBytes = Encoding.UTF8.GetBytes(
            "%PDF-1.4\nCERTIFICATE OF WORK AT HEIGHT INSURANCE\nPolicy No: POL-TEST-2026\nCUIT: 20-30123456-3\nValid Until: 2028-12-31\n");
        var probeRequest = new DocumentPreVerificationRequest(
            CredentialId: Guid.NewGuid(),
            TenantId: tenantId,
            RuleCode: "WORK-AT-HEIGHT-INS",
            FileName: "byoai-connection-test.pdf",
            ContentType: "application/pdf",
            ContentBytes: sampleBytes,
            SubmittedPolicyNumber: "POL-TEST-2026",
            SubmittedExpiresAtUtc: new DateTimeOffset(2028, 12, 31, 0, 0, 0, TimeSpan.Zero),
            ExpectedSubjectLabel: "Connection Test");

        try
        {
            AiEndpointSecurityGuard.ValidateProviderAndEndpoint(settings.Provider, settings.Endpoint, platformOptions);

            DocumentPreVerificationResult res;
            if (settings.Provider == AiProviderKind.Local)
            {
                res = await AnalyzeLocallyWithPdfTextAsync(probeRequest, ct).ConfigureAwait(false);
            }
            else if (!CanInvokeExternalProvider(settings))
            {
                return new AiConnectionTestResult(
                    Success: false,
                    Provider: settings.Provider.ToString(),
                    Model: model,
                    LatencyMs: sw.ElapsedMilliseconds,
                    ExtractedPolicyNumber: null,
                    ExtractedTaxId: null,
                    ExtractedExpiresAtUtc: null,
                    ErrorMessage: $"Provider '{settings.Provider}' is missing its required endpoint URL or API key.");
            }
            else
            {
                res = await DispatchExternalAsync(probeRequest, settings, ct).ConfigureAwait(false);
            }

            return new AiConnectionTestResult(
                Success: true,
                Provider: res.Provider,
                Model: model,
                LatencyMs: sw.ElapsedMilliseconds,
                ExtractedPolicyNumber: res.ExtractedPolicyNumber,
                ExtractedTaxId: res.ExtractedTaxId,
                ExtractedExpiresAtUtc: res.ExtractedExpiresAtUtc,
                ErrorMessage: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _optimizer.InvalidateTenantCache(tenantId);
            return new AiConnectionTestResult(
                Success: false,
                Provider: settings.Provider.ToString(),
                Model: model,
                LatencyMs: sw.ElapsedMilliseconds,
                ExtractedPolicyNumber: null,
                ExtractedTaxId: null,
                ExtractedExpiresAtUtc: null,
                ErrorMessage: ex.Message);
        }
    }

    private static bool CanInvokeExternalProvider(EffectiveAiSettings settings) => settings.Provider switch
    {
        AiProviderKind.Local => false,
        AiProviderKind.Ollama => !string.IsNullOrWhiteSpace(settings.Endpoint),
        AiProviderKind.OpenAiCompatible => !string.IsNullOrWhiteSpace(settings.Endpoint),
        AiProviderKind.AzureOpenAi => !string.IsNullOrWhiteSpace(settings.Endpoint)
            && !string.IsNullOrWhiteSpace(settings.AzureDeployment)
            && !string.IsNullOrWhiteSpace(settings.ApiKey),
        AiProviderKind.Gemini => !string.IsNullOrWhiteSpace(settings.ApiKey),
        AiProviderKind.Anthropic => !string.IsNullOrWhiteSpace(settings.ApiKey),
        _ => false
    };

    private async Task<DocumentPreVerificationResult> AnalyzeLocallyWithPdfTextAsync(
        DocumentPreVerificationRequest request,
        CancellationToken ct)
    {
        if (PdfTextExtractor.IsPdf(request.ContentBytes, request.ContentType))
        {
            var extractedText = PdfTextExtractor.ExtractText(request.ContentBytes, request.ContentType);
            if (!string.IsNullOrWhiteSpace(extractedText))
            {
                var enriched = request with { ContentBytes = Encoding.UTF8.GetBytes(extractedText) };
                return await localFallback.AnalyzeAsync(enriched, ct).ConfigureAwait(false);
            }
        }

        return await localFallback.AnalyzeAsync(request, ct).ConfigureAwait(false);
    }

    private Task<DocumentPreVerificationResult> DispatchExternalAsync(
        DocumentPreVerificationRequest request,
        EffectiveAiSettings settings,
        CancellationToken ct) => settings.Provider switch
    {
        AiProviderKind.Ollama => AnalyzeWithOllamaAsync(request, settings, ct),
        AiProviderKind.OpenAiCompatible => AnalyzeWithOpenAiAsync(request, settings, isAzure: false, ct),
        AiProviderKind.AzureOpenAi => AnalyzeWithOpenAiAsync(request, settings, isAzure: true, ct),
        AiProviderKind.Gemini => AnalyzeWithGeminiAsync(request, settings, ct),
        AiProviderKind.Anthropic => AnalyzeWithAnthropicAsync(request, settings, ct),
        _ => AnalyzeLocallyWithPdfTextAsync(request, ct)
    };

    private static void RecordTelemetry(
        string tenantId,
        string provider,
        bool usedFallback,
        int mismatches,
        double durationMs,
        Activity? activity)
    {
        activity?.SetTag("ai.used_fallback", usedFallback);
        activity?.SetTag("ai.mismatches", mismatches);
        DocumentaTelemetry.AiPreVerifications.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", tenantId),
            new KeyValuePair<string, object?>("provider", provider),
            new KeyValuePair<string, object?>("fallback", usedFallback));
        DocumentaTelemetry.AiPreVerificationDurationMs.Record(
            durationMs,
            new KeyValuePair<string, object?>("provider", provider));
    }

    private static string StripCodeFences(string raw)
    {
        var trimmed = raw.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewline = trimmed.IndexOf('\n');
        if (firstNewline >= 0)
        {
            trimmed = trimmed[(firstNewline + 1)..];
        }

        var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence >= 0)
        {
            trimmed = trimmed[..lastFence];
        }

        return trimmed.Trim();
    }

    private DocumentPreVerificationResult FinalizeExternalResult(
        DocumentPreVerificationRequest request,
        string providerName,
        string? jsonText,
        ParsedLlmTokenUsage usage,
        bool usedPdfTextCompaction)
    {
        var parsed = ParseLlmJsonResult(request, providerName, jsonText);
        var baseline = AiTokenOptimizer.EstimateUnoptimizedBaselineTokens(request.ContentBytes, request.ContentType);
        var actualConsumed = usage.PromptTokens + usage.CompletionTokens;
        var saved = usedPdfTextCompaction ? Math.Max(0, baseline - actualConsumed) : 0;
        var strategy = usedPdfTextCompaction ? "pdf-text-compact" : "none";

        _optimizer.RecordExternalUsage(
            request.TenantId,
            providerName,
            usage.PromptTokens,
            usage.CompletionTokens,
            saved,
            strategy);

        return parsed with
        {
            PromptTokens = usage.PromptTokens,
            CompletionTokens = usage.CompletionTokens,
            EstimatedTokensSaved = saved,
            OptimizationApplied = strategy
        };
    }

    private static DocumentPreVerificationResult ParseLlmJsonResult(
        DocumentPreVerificationRequest request,
        string providerName,
        string? jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            throw new InvalidOperationException("LLM returned an empty extraction payload.");
        }

        var cleaned = StripCodeFences(jsonText);
        using var extracted = JsonDocument.Parse(cleaned);
        var root = extracted.RootElement;

        var policy = root.TryGetProperty("policyNumber", out var pEl) && pEl.ValueKind == JsonValueKind.String
            ? pEl.GetString()
            : null;
        var taxId = root.TryGetProperty("taxId", out var tEl) && tEl.ValueKind == JsonValueKind.String
            ? tEl.GetString()
            : null;

        DateTimeOffset? expiresAt = null;
        if (root.TryGetProperty("expiresAtUtc", out var eEl) && eEl.ValueKind == JsonValueKind.String)
        {
            var rawDate = eEl.GetString();
            if (DateTimeOffset.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            {
                expiresAt = parsed.ToUniversalTime();
            }
        }

        var keywords = new List<string>();
        if (root.TryGetProperty("keywords", out var kEl) && kEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in kEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                {
                    keywords.Add(item.GetString()!.Trim());
                }
            }
        }

        var confidence = root.TryGetProperty("confidenceScore", out var cEl) && cEl.ValueKind == JsonValueKind.Number
            ? Math.Clamp(cEl.GetDouble(), 0.0, 1.0)
            : 0.75;

        var summary = root.TryGetProperty("summary", out var sEl) && sEl.ValueKind == JsonValueKind.String
            ? sEl.GetString() ?? "AI pre-verification completed."
            : "AI pre-verification completed. Human compliance approval is still required.";

        var mismatches = LocalHeuristicPreVerifier.ComputeMismatches(request, policy, expiresAt);

        return new DocumentPreVerificationResult(
            CredentialId: request.CredentialId,
            TenantId: SlugNormalizer.Normalize(request.TenantId),
            Provider: providerName,
            ExtractedPolicyNumber: policy,
            ExtractedTaxId: taxId,
            ExtractedExpiresAtUtc: expiresAt,
            DetectedKeywords: keywords,
            ConfidenceScore: Math.Round(confidence, 2),
            Mismatches: mismatches,
            Summary: summary,
            AnalyzedAtUtc: DateTimeOffset.UtcNow);
    }
}
