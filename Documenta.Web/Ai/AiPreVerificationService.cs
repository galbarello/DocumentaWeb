using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage.Blobs;

namespace Documenta.Web.Ai;

public sealed class AiPreVerificationOptions
{
    public const string SectionName = "AiPreVerification";

    /// <summary>
    /// Supported values: "Local" (built-in air-gap regex/heuristic extractor), "Gemini", or "OpenAiCompatible" (OpenAI / Ollama / vLLM).
    /// </summary>
    public string Provider { get; set; } = "Local";
    public string Endpoint { get; set; } = string.Empty;
    public string Model { get; set; } = "gemini-2.5-flash";
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 15;
}

public sealed class PluggableDocumentPreVerifier(
    AiPreVerificationOptions options,
    LocalHeuristicPreVerifier localFallback,
    IHttpClientFactory httpClientFactory,
    ILogger<PluggableDocumentPreVerifier> logger) : IDocumentPreVerifier
{
    private const string ExtractionPrompt =
        "Extract compliance certificate fields from this document and reply ONLY with valid JSON: "
        + "{\"policyNumber\": string|null, \"taxId\": string|null, \"expiresAtUtc\": \"YYYY-MM-DD\"|null, \"keywords\": string[], \"confidenceScore\": number, \"summary\": string}. "
        + "Never fabricate dates or policy numbers; return null if absent.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<DocumentPreVerificationResult> AnalyzeAsync(
        DocumentPreVerificationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var provider = (options.Provider ?? "Local").Trim();
        if (string.Equals(provider, "Local", StringComparison.OrdinalIgnoreCase)
            || (string.Equals(provider, "Gemini", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(options.ApiKey))
            || (string.Equals(provider, "OpenAiCompatible", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(options.Endpoint)))
        {
            return await localFallback.AnalyzeAsync(request, ct).ConfigureAwait(false);
        }

        try
        {
            if (string.Equals(provider, "Gemini", StringComparison.OrdinalIgnoreCase))
            {
                return await AnalyzeWithGeminiAsync(request, ct).ConfigureAwait(false);
            }

            if (string.Equals(provider, "OpenAiCompatible", StringComparison.OrdinalIgnoreCase))
            {
                return await AnalyzeWithOpenAiCompatibleAsync(request, ct).ConfigureAwait(false);
            }

            return await localFallback.AnalyzeAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "External AI pre-verification provider '{Provider}' failed for credential {CredentialId}; falling back to local air-gap extractor.",
                provider,
                request.CredentialId);
            return await localFallback.AnalyzeAsync(request, ct).ConfigureAwait(false);
        }
    }

    private async Task<DocumentPreVerificationResult> AnalyzeWithGeminiAsync(
        DocumentPreVerificationRequest request,
        CancellationToken ct)
    {
        var model = string.IsNullOrWhiteSpace(options.Model) ? "gemini-2.5-flash" : options.Model.Trim();
        var baseUrl = string.IsNullOrWhiteSpace(options.Endpoint)
            ? "https://generativelanguage.googleapis.com"
            : options.Endpoint.Trim().TrimEnd('/');

        var url = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(options.ApiKey.Trim())}";

        var parts = new List<object> { new { text = ExtractionPrompt } };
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

        var client = httpClientFactory.CreateClient("DocumentaAi");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 3, 60));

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

    private async Task<DocumentPreVerificationResult> AnalyzeWithOpenAiCompatibleAsync(
        DocumentPreVerificationRequest request,
        CancellationToken ct)
    {
        var model = string.IsNullOrWhiteSpace(options.Model) ? "gpt-4o-mini" : options.Model.Trim();
        var baseUrl = options.Endpoint.Trim().TrimEnd('/');
        var url = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/v1/chat/completions";

        var snippet = Encoding.UTF8.GetString(request.ContentBytes.Take(16384).ToArray());
        var payload = new
        {
            model,
            temperature = 0.0,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = ExtractionPrompt },
                new
                {
                    role = "user",
                    content = $"File: {request.FileName} ({request.ContentType})\nRule: {request.RuleCode}\nContent:\n{snippet}"
                }
            }
        };

        var client = httpClientFactory.CreateClient("DocumentaAi");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 3, 60));

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey.Trim());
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

        return ParseLlmJsonResult(request, $"openai-compatible:{model}", text);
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

        using var extracted = JsonDocument.Parse(jsonText);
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
    private const int MaxAnalyzedBytes = 2 * 1024 * 1024;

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
