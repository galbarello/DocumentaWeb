using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Observability;
using Documenta.Infrastructure.Storage.Blobs;

namespace Documenta.Web.Ai;

public sealed class AiPreVerificationOptions
{
    public const string SectionName = "AiPreVerification";

    /// <summary>
    /// Supported values: "Local", "Ollama", "OpenAiCompatible", "AzureOpenAi", "Gemini", "Anthropic".
    /// </summary>
    public string Provider { get; set; } = "Local";
    public string Endpoint { get; set; } = string.Empty;
    public string Model { get; set; } = "documenta-ocr";
    public string ApiKey { get; set; } = string.Empty;
    public string AzureDeployment { get; set; } = string.Empty;
    public string AzureApiVersion { get; set; } = "2024-10-21";
    public int TimeoutSeconds { get; set; } = 30;
    public bool AllowVision { get; set; } = true;
    public string EncryptionKey { get; set; } = string.Empty;
    public bool LockToLocalOnly { get; set; }
    public bool AllowPrivateNetworkEndpoints { get; set; } = true;
    public bool AllowInsecureHttpEndpoints { get; set; }
    public List<string> AllowedHosts { get; set; } = [];

    public AiProviderKind ParseProviderKind() =>
        Enum.TryParse<AiProviderKind>(Provider?.Trim(), ignoreCase: true, out var parsed)
            ? parsed
            : AiProviderKind.Local;
}

public sealed record EffectiveAiSettings(
    AiProviderKind Provider,
    string? Endpoint,
    string? Model,
    string? ApiKey,
    string? ApiKeyHint,
    string? AzureDeployment,
    string? AzureApiVersion,
    int TimeoutSeconds,
    bool AllowVision,
    string? CustomInstructions,
    bool IsTenantOverride,
    string? UpdatedByDisplayName,
    DateTimeOffset? UpdatedAtUtc);

public sealed record UpdateTenantAiConfigRequest(
    AiProviderKind Provider,
    string? Endpoint,
    string? Model,
    string? ApiKey,
    bool ClearApiKey = false,
    string? AzureDeployment = null,
    string? AzureApiVersion = null,
    int TimeoutSeconds = 30,
    bool AllowVision = true,
    string? CustomInstructions = null);

public sealed record AiConnectionTestResult(
    bool Success,
    string Provider,
    string Model,
    long LatencyMs,
    string? ExtractedPolicyNumber,
    string? ExtractedTaxId,
    DateTimeOffset? ExtractedExpiresAtUtc,
    string? ErrorMessage);

public sealed class TenantAiConfigService(
    ITenantAiConfigStore configStore,
    AiPreVerificationOptions platformOptions,
    AiSecretProtector protector)
{
    public async Task<EffectiveAiSettings> ResolveEffectiveAsync(string tenantId, CancellationToken ct = default)
    {
        var tenantOverride = await configStore.GetAsync(tenantId, ct).ConfigureAwait(false);
        if (tenantOverride is not null)
        {
            string? decryptedKey = null;
            if (!string.IsNullOrWhiteSpace(tenantOverride.EncryptedApiKey))
            {
                decryptedKey = protector.Unprotect(tenantOverride.EncryptedApiKey);
            }

            return new EffectiveAiSettings(
                Provider: tenantOverride.Provider,
                Endpoint: tenantOverride.Endpoint,
                Model: tenantOverride.Model,
                ApiKey: decryptedKey,
                ApiKeyHint: tenantOverride.ApiKeyHint,
                AzureDeployment: tenantOverride.AzureDeployment,
                AzureApiVersion: tenantOverride.AzureApiVersion,
                TimeoutSeconds: Math.Clamp(tenantOverride.TimeoutSeconds, 3, 120),
                AllowVision: tenantOverride.AllowVision,
                CustomInstructions: tenantOverride.CustomInstructions,
                IsTenantOverride: true,
                UpdatedByDisplayName: tenantOverride.UpdatedByDisplayName,
                UpdatedAtUtc: tenantOverride.UpdatedAtUtc);
        }

        var platformKey = string.IsNullOrWhiteSpace(platformOptions.ApiKey) ? null : platformOptions.ApiKey.Trim();
        return new EffectiveAiSettings(
            Provider: platformOptions.ParseProviderKind(),
            Endpoint: string.IsNullOrWhiteSpace(platformOptions.Endpoint) ? null : platformOptions.Endpoint.Trim(),
            Model: string.IsNullOrWhiteSpace(platformOptions.Model) ? null : platformOptions.Model.Trim(),
            ApiKey: platformKey,
            ApiKeyHint: platformKey is null ? null : AiSecretProtector.BuildHint(platformKey),
            AzureDeployment: string.IsNullOrWhiteSpace(platformOptions.AzureDeployment) ? null : platformOptions.AzureDeployment.Trim(),
            AzureApiVersion: string.IsNullOrWhiteSpace(platformOptions.AzureApiVersion) ? "2024-10-21" : platformOptions.AzureApiVersion.Trim(),
            TimeoutSeconds: Math.Clamp(platformOptions.TimeoutSeconds, 3, 120),
            AllowVision: platformOptions.AllowVision,
            CustomInstructions: null,
            IsTenantOverride: false,
            UpdatedByDisplayName: null,
            UpdatedAtUtc: null);
    }

    public async Task<TenantAiProviderConfigView> GetViewAsync(string tenantId, CancellationToken ct = default)
    {
        var eff = await ResolveEffectiveAsync(tenantId, ct).ConfigureAwait(false);
        return new TenantAiProviderConfigView(
            TenantId: tenantId.Trim().ToLowerInvariant(),
            Provider: eff.Provider,
            Endpoint: eff.Endpoint,
            Model: eff.Model,
            HasApiKey: !string.IsNullOrWhiteSpace(eff.ApiKey),
            ApiKeyHint: eff.ApiKeyHint,
            AzureDeployment: eff.AzureDeployment,
            AzureApiVersion: eff.AzureApiVersion,
            TimeoutSeconds: eff.TimeoutSeconds,
            AllowVision: eff.AllowVision,
            CustomInstructions: eff.CustomInstructions,
            IsTenantOverride: eff.IsTenantOverride,
            PlatformAirGapLocked: platformOptions.LockToLocalOnly,
            UpdatedByDisplayName: eff.UpdatedByDisplayName,
            UpdatedAtUtc: eff.UpdatedAtUtc);
    }

    public async Task<TenantAiProviderConfigView> SaveTenantConfigAsync(
        string tenantId,
        UpdateTenantAiConfigRequest request,
        TenantActorContext actor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
        AiEndpointSecurityGuard.ValidateProviderAndEndpoint(request.Provider, request.Endpoint, platformOptions);

        if (request.Provider == AiProviderKind.AzureOpenAi && string.IsNullOrWhiteSpace(request.AzureDeployment))
        {
            throw DomainError.Named("invalid-ai-config", "AzureDeployment is required when using AzureOpenAi.");
        }

        if (request.CustomInstructions is { Length: > 1000 })
        {
            throw DomainError.Named("invalid-ai-config", "CustomInstructions cannot exceed 1000 characters.");
        }

        var existing = await configStore.GetAsync(tenantId, ct).ConfigureAwait(false);
        string? encryptedKey;
        string? keyHint;

        if (request.ClearApiKey)
        {
            encryptedKey = null;
            keyHint = null;
        }
        else if (!string.IsNullOrWhiteSpace(request.ApiKey))
        {
            (encryptedKey, keyHint) = protector.Protect(request.ApiKey);
        }
        else
        {
            encryptedKey = existing?.EncryptedApiKey;
            keyHint = existing?.ApiKeyHint;
        }

        var requiresKey = request.Provider is AiProviderKind.Gemini or AiProviderKind.Anthropic or AiProviderKind.AzureOpenAi;
        if (requiresKey && string.IsNullOrWhiteSpace(encryptedKey))
        {
            throw DomainError.Named(
                "missing-ai-api-key",
                "An API key is required for provider '{0}'.",
                request.Provider);
        }

        var saved = new TenantAiProviderConfig(
            TenantId: tenantId.Trim().ToLowerInvariant(),
            Provider: request.Provider,
            Endpoint: string.IsNullOrWhiteSpace(request.Endpoint) ? null : request.Endpoint.Trim(),
            Model: string.IsNullOrWhiteSpace(request.Model) ? DefaultModelFor(request.Provider) : request.Model.Trim(),
            EncryptedApiKey: encryptedKey,
            ApiKeyHint: keyHint,
            AzureDeployment: string.IsNullOrWhiteSpace(request.AzureDeployment) ? null : request.AzureDeployment.Trim(),
            AzureApiVersion: string.IsNullOrWhiteSpace(request.AzureApiVersion) ? "2024-10-21" : request.AzureApiVersion.Trim(),
            TimeoutSeconds: Math.Clamp(request.TimeoutSeconds, 3, 120),
            AllowVision: request.AllowVision,
            CustomInstructions: string.IsNullOrWhiteSpace(request.CustomInstructions) ? null : request.CustomInstructions.Trim(),
            UpdatedByActorId: actor.ActorId,
            UpdatedByDisplayName: actor.DisplayName,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        await configStore.SaveAsync(saved, ct).ConfigureAwait(false);
        return await GetViewAsync(tenantId, ct).ConfigureAwait(false);
    }

    public async Task<TenantAiProviderConfigView> ResetTenantConfigAsync(
        string tenantId,
        TenantActorContext actor,
        CancellationToken ct = default)
    {
        TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
        await configStore.DeleteAsync(tenantId, ct).ConfigureAwait(false);
        return await GetViewAsync(tenantId, ct).ConfigureAwait(false);
    }

    public static string DefaultModelFor(AiProviderKind provider) => provider switch
    {
        AiProviderKind.Ollama => "documenta-ocr",
        AiProviderKind.OpenAiCompatible => "gpt-4o-mini",
        AiProviderKind.AzureOpenAi => "gpt-4o-mini",
        AiProviderKind.Gemini => "gemini-2.5-flash",
        AiProviderKind.Anthropic => "claude-3-5-haiku-latest",
        _ => "heuristic-local"
    };
}

public sealed class PluggableDocumentPreVerifier(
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

    private static string BuildSystemPrompt(EffectiveAiSettings settings) =>
        string.IsNullOrWhiteSpace(settings.CustomInstructions)
            ? BaseExtractionPrompt
            : $"{BaseExtractionPrompt}\nTenant-specific compliance instructions: {settings.CustomInstructions}";

    private async Task<DocumentPreVerificationResult> AnalyzeWithOllamaAsync(
        DocumentPreVerificationRequest request,
        EffectiveAiSettings settings,
        CancellationToken ct)
    {
        var model = string.IsNullOrWhiteSpace(settings.Model) ? "documenta-ocr" : settings.Model.Trim();
        var baseUrl = settings.Endpoint!.Trim().TrimEnd('/');
        var url = baseUrl.EndsWith("/api/chat", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/api/chat";

        var isImage = settings.AllowVision && PdfTextExtractor.IsImageContentType(request.ContentType) && request.ContentBytes.Length > 0;
        var extractedText = isImage ? string.Empty : PdfTextExtractor.ExtractText(request.ContentBytes, request.ContentType);

        var userText = isImage
            ? $"Inspect this compliance certificate image ({request.FileName}, rule {request.RuleCode}) and extract the required JSON fields."
            : $"File: {request.FileName} ({request.ContentType})\nRule: {request.RuleCode}\nExtracted document text:\n{extractedText}";

        object userMessage = isImage
            ? new { role = "user", content = userText, images = new[] { Convert.ToBase64String(request.ContentBytes) } }
            : new { role = "user", content = userText };

        var payload = new
        {
            model,
            stream = false,
            format = OllamaJsonSchema,
            options = new { temperature = 0.0 },
            messages = new object[]
            {
                new { role = "system", content = BuildSystemPrompt(settings) },
                userMessage
            }
        };

        var client = CreateClient(settings);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        }

        using var response = await client.SendAsync(httpRequest, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement.GetProperty("message").GetProperty("content").GetString();
        return ParseLlmJsonResult(request, $"ollama:{model}", text);
    }

    private async Task<DocumentPreVerificationResult> AnalyzeWithOpenAiAsync(
        DocumentPreVerificationRequest request,
        EffectiveAiSettings settings,
        bool isAzure,
        CancellationToken ct)
    {
        var model = string.IsNullOrWhiteSpace(settings.Model) ? "gpt-4o-mini" : settings.Model.Trim();
        var baseUrl = settings.Endpoint!.Trim().TrimEnd('/');

        string url;
        if (isAzure)
        {
            var deployment = Uri.EscapeDataString(settings.AzureDeployment!.Trim());
            var apiVersion = Uri.EscapeDataString(string.IsNullOrWhiteSpace(settings.AzureApiVersion) ? "2024-10-21" : settings.AzureApiVersion.Trim());
            url = $"{baseUrl}/openai/deployments/{deployment}/chat/completions?api-version={apiVersion}";
        }
        else
        {
            url = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
                ? baseUrl
                : baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                    ? $"{baseUrl}/chat/completions"
                    : $"{baseUrl}/v1/chat/completions";
        }

        var isImage = settings.AllowVision && PdfTextExtractor.IsImageContentType(request.ContentType) && request.ContentBytes.Length > 0;
        object userContent;
        if (isImage)
        {
            var mime = string.IsNullOrWhiteSpace(request.ContentType) ? "image/jpeg" : request.ContentType.Trim();
            var dataUrl = $"data:{mime};base64,{Convert.ToBase64String(request.ContentBytes)}";
            userContent = new object[]
            {
                new { type = "text", text = $"Inspect this compliance certificate image ({request.FileName}, rule {request.RuleCode}) and return the JSON extraction." },
                new { type = "image_url", image_url = new { url = dataUrl } }
            };
        }
        else
        {
            var extractedText = PdfTextExtractor.ExtractText(request.ContentBytes, request.ContentType);
            userContent = $"File: {request.FileName} ({request.ContentType})\nRule: {request.RuleCode}\nContent:\n{extractedText}";
        }

        var payload = new
        {
            model,
            temperature = 0.0,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = BuildSystemPrompt(settings) },
                new { role = "user", content = userContent }
            }
        };

        var client = CreateClient(settings);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            if (isAzure)
            {
                httpRequest.Headers.TryAddWithoutValidation("api-key", settings.ApiKey.Trim());
            }
            else
            {
                httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
            }
        }

        using var response = await client.SendAsync(httpRequest, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        var providerTag = isAzure ? $"azure-openai:{settings.AzureDeployment}" : $"openai-compatible:{model}";
        return ParseLlmJsonResult(request, providerTag, text);
    }

    private async Task<DocumentPreVerificationResult> AnalyzeWithGeminiAsync(
        DocumentPreVerificationRequest request,
        EffectiveAiSettings settings,
        CancellationToken ct)
    {
        var model = string.IsNullOrWhiteSpace(settings.Model) ? "gemini-2.5-flash" : settings.Model.Trim();
        var baseUrl = string.IsNullOrWhiteSpace(settings.Endpoint)
            ? "https://generativelanguage.googleapis.com"
            : settings.Endpoint.Trim().TrimEnd('/');

        var url = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(settings.ApiKey!.Trim())}";

        var parts = new List<object> { new { text = BuildSystemPrompt(settings) } };
        if (request.ContentBytes.Length > 0)
        {
            parts.Add(new
            {
                inline_data = new
                {
                    mime_type = string.IsNullOrWhiteSpace(request.ContentType) ? "application/pdf" : request.ContentType,
                    data = Convert.ToBase64String(request.ContentBytes)
                }
            });
        }

        var payload = new
        {
            contents = new[] { new { parts } },
            generationConfig = new { responseMimeType = "application/json", temperature = 0.0 }
        };

        var client = CreateClient(settings);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(httpRequest, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();

        return ParseLlmJsonResult(request, $"gemini:{model}", text);
    }

    private async Task<DocumentPreVerificationResult> AnalyzeWithAnthropicAsync(
        DocumentPreVerificationRequest request,
        EffectiveAiSettings settings,
        CancellationToken ct)
    {
        var model = string.IsNullOrWhiteSpace(settings.Model) ? "claude-3-5-haiku-latest" : settings.Model.Trim();
        var baseUrl = string.IsNullOrWhiteSpace(settings.Endpoint)
            ? "https://api.anthropic.com"
            : settings.Endpoint.Trim().TrimEnd('/');
        var url = baseUrl.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/v1/messages";

        var blocks = new List<object>();
        if (request.ContentBytes.Length > 0 && settings.AllowVision && PdfTextExtractor.IsImageContentType(request.ContentType))
        {
            blocks.Add(new
            {
                type = "image",
                source = new
                {
                    type = "base64",
                    media_type = request.ContentType.Trim(),
                    data = Convert.ToBase64String(request.ContentBytes)
                }
            });
            blocks.Add(new { type = "text", text = $"File: {request.FileName}, Rule: {request.RuleCode}. Return ONLY the requested JSON." });
        }
        else if (request.ContentBytes.Length > 0 && PdfTextExtractor.IsPdf(request.ContentBytes, request.ContentType))
        {
            blocks.Add(new
            {
                type = "document",
                source = new
                {
                    type = "base64",
                    media_type = "application/pdf",
                    data = Convert.ToBase64String(request.ContentBytes)
                }
            });
            blocks.Add(new { type = "text", text = $"File: {request.FileName}, Rule: {request.RuleCode}. Return ONLY the requested JSON." });
        }
        else
        {
            var extractedText = PdfTextExtractor.ExtractText(request.ContentBytes, request.ContentType);
            blocks.Add(new { type = "text", text = $"File: {request.FileName}, Rule: {request.RuleCode}\nContent:\n{extractedText}" });
        }

        var payload = new
        {
            model,
            max_tokens = 512,
            temperature = 0.0,
            system = BuildSystemPrompt(settings),
            messages = new[] { new { role = "user", content = blocks } }
        };

        var client = CreateClient(settings);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.TryAddWithoutValidation("x-api-key", settings.ApiKey!.Trim());
        httpRequest.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");

        using var response = await client.SendAsync(httpRequest, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement.GetProperty("content")[0].GetProperty("text").GetString();
        return ParseLlmJsonResult(request, $"anthropic:{model}", text);
    }

    private HttpClient CreateClient(EffectiveAiSettings settings)
    {
        var client = httpClientFactory.CreateClient("DocumentaAi");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 3, 120));
        return client;
    }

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
            TenantId: request.TenantId.Trim().ToLowerInvariant(),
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

public sealed class CredentialPreVerificationCoordinator(
    IGatePassReadStore readStore,
    IBlobStorage blobStorage,
    IDocumentPreVerifier verifier,
    IDocumentPreVerificationStore preVerificationStore)
{
    private const int MaxAnalyzedBytes = 4 * 1024 * 1024;

    public async Task<DocumentPreVerificationResult> PreVerifyCredentialAsync(
        string tenantId,
        Guid credentialId,
        CancellationToken ct = default)
    {
        var credential = await readStore.GetCredentialByIdAsync(tenantId, credentialId, ct).ConfigureAwait(false);
        if (credential is null)
        {
            throw DomainError.Named("credential-not-found", "Credential '{0}' was not found.", credentialId);
        }

        byte[] contentBytes = [];
        if (!string.IsNullOrWhiteSpace(credential.StorageKey))
        {
            try
            {
                await using var blob = await blobStorage.GetAsync(tenantId, credential.StorageKey, ct).ConfigureAwait(false);
                if (blob is not null)
                {
                    using var ms = new MemoryStream();
                    var buffer = new byte[8192];
                    int read;
                    while ((read = await blob.Content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0
                        && ms.Length < MaxAnalyzedBytes)
                    {
                        var toWrite = (int)Math.Min(read, MaxAnalyzedBytes - ms.Length);
                        ms.Write(buffer, 0, toWrite);
                    }

                    contentBytes = ms.ToArray();
                }
            }
            catch
            {
                // Seeded placeholder credentials may not have an underlying binary blob; proceed with empty bytes.
                contentBytes = [];
            }
        }

        var request = new DocumentPreVerificationRequest(
            CredentialId: credential.Id,
            TenantId: credential.TenantId,
            RuleCode: credential.RuleCode,
            FileName: credential.FileName,
            ContentType: credential.ContentType,
            ContentBytes: contentBytes,
            SubmittedPolicyNumber: credential.PolicyNumber,
            SubmittedExpiresAtUtc: credential.ExpiresAtUtc,
            ExpectedSubjectLabel: credential.SubjectId);

        var result = await verifier.AnalyzeAsync(request, ct).ConfigureAwait(false);
        await preVerificationStore.SaveAsync(result, ct).ConfigureAwait(false);
        return result;
    }
}
