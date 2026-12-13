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
    ILogger<PluggableDocumentPreVerifier> logger) : IDocumentPreVerifier
{
    private const string BaseExtractionPrompt =
        "You are a compliance document extraction assistant for industrial contractor access control (English and Spanish). "
        + "Extract fields from the attached certificate/document and reply ONLY with valid JSON matching this schema: "
        + "{\"policyNumber\": string|null, \"taxId\": string|null, \"expiresAtUtc\": \"YYYY-MM-DD\"|null, "
        + "\"keywords\": string[], \"confidenceScore\": number, \"summary\": string}. "
        + "Recognize insurance policy numbers (POL/ART/INS/CERT/Póliza), tax IDs (CUIT/RUT/EIN/TAX), and expiration dates (Valid Until / Vencimiento / Vigencia hasta). "
        + "Never fabricate dates or policy numbers; return null if absent.";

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
        activity?.SetTag("ai.provider", settings.Provider.ToString());
        activity?.SetTag("ai.model", settings.Model ?? TenantAiConfigService.DefaultModelFor(settings.Provider));

        if (!CanInvokeExternalProvider(settings))
        {
            var localRes = await AnalyzeLocallyWithPdfTextAsync(request, ct).ConfigureAwait(false);
            RecordTelemetry(request.TenantId, settings.Provider.ToString(), usedFallback: false, localRes.Mismatches.Count, sw.Elapsed.TotalMilliseconds, activity);
            return localRes;
        }

        try
        {
            AiEndpointSecurityGuard.ValidateProviderAndEndpoint(settings.Provider, settings.Endpoint, platformOptions);
            var result = await DispatchExternalAsync(request, settings, ct).ConfigureAwait(false);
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

    public async Task<AiConnectionTestResult> TestConnectionAsync(
        string tenantId,
        CancellationToken ct = default)
    {
        var settings = await configService.ResolveEffectiveAsync(tenantId, ct).ConfigureAwait(false);
        var model = settings.Model ?? TenantAiConfigService.DefaultModelFor(settings.Provider);
        var sw = Stopwatch.StartNew();

        var sampleBytes = Encoding.UTF8.GetBytes(
            "%PDF-1.4\nCERTIFICATE OF WORK AT HEIGHT INSURANCE\nPolicy No: POL-TEST-2026\nCUIT: 30-71234567-9\nValid Until: 2028-12-31\n");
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

