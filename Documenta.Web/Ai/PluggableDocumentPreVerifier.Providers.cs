using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;

namespace Documenta.Web.Ai;

public sealed partial class PluggableDocumentPreVerifier
{
    private static string BuildSystemPrompt(EffectiveAiSettings settings) =>
        string.IsNullOrWhiteSpace(settings.CustomInstructions)
            ? BaseExtractionPrompt
            : $"{BaseExtractionPrompt}\nTenant rules: {settings.CustomInstructions}";

    private int ResolvedMaxTextChars => Math.Clamp(platformOptions.MaxExtractedTextChars, 512, 16384);
    private int ResolvedMaxOutputTokens => Math.Clamp(platformOptions.MaxOutputTokens, 96, 1024);
    private int ResolvedTextFirstPdfMinChars => Math.Max(60, platformOptions.TextFirstPdfMinChars);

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
        var compactText = isImage
            ? string.Empty
            : PdfTextExtractor.ExtractCompactForLlm(request.ContentBytes, request.ContentType, ResolvedMaxTextChars);

        var sysPrompt = BuildSystemPrompt(settings);
        var userText = isImage
            ? $"Certificate image ({request.FileName}, rule {request.RuleCode}). Extract JSON."
            : $"File:{request.FileName} Rule:{request.RuleCode}\n{compactText}";

        object userMessage = isImage
            ? new { role = "user", content = userText, images = new[] { Convert.ToBase64String(request.ContentBytes) } }
            : new { role = "user", content = userText };

        var payload = new
        {
            model,
            stream = false,
            format = OllamaJsonSchema,
            options = new { temperature = 0.0, num_predict = ResolvedMaxOutputTokens },
            messages = new object[]
            {
                new { role = "system", content = sysPrompt },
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
        var usage = AiTokenOptimizer.ParseOpenAiOrOllamaUsage(
            doc.RootElement,
            fallbackPromptChars: sysPrompt.Length + userText.Length,
            fallbackCompletionChars: text?.Length ?? 64);

        return FinalizeExternalResult(
            request,
            $"ollama:{model}",
            text,
            usage,
            usedPdfTextCompaction: !isImage && compactText.Length >= ResolvedTextFirstPdfMinChars);
    }

    private async Task<DocumentPreVerificationResult> AnalyzeWithOpenAiAsync(
        DocumentPreVerificationRequest request,
        EffectiveAiSettings settings,
        bool isAzure,
        CancellationToken ct)
    {
        var model = string.IsNullOrWhiteSpace(settings.Model) ? "gpt-4o-mini" : settings.Model.Trim();
        var url = BuildOpenAiEndpointUrl(settings, isAzure);
        var sysPrompt = BuildSystemPrompt(settings);

        var isImage = settings.AllowVision && PdfTextExtractor.IsImageContentType(request.ContentType) && request.ContentBytes.Length > 0;
        object userContent;
        int promptCharEstimate;

        if (isImage)
        {
            var mime = string.IsNullOrWhiteSpace(request.ContentType) ? "image/jpeg" : request.ContentType.Trim();
            var dataUrl = $"data:{mime};base64,{Convert.ToBase64String(request.ContentBytes)}";
            var caption = $"Certificate image ({request.FileName}, rule {request.RuleCode}). Return JSON.";
            userContent = new object[]
            {
                new { type = "text", text = caption },
                new { type = "image_url", image_url = new { url = dataUrl, detail = "low" } }
            };
            promptCharEstimate = sysPrompt.Length + caption.Length + 340;
        }
        else
        {
            var compactText = PdfTextExtractor.ExtractCompactForLlm(request.ContentBytes, request.ContentType, ResolvedMaxTextChars);
            var textBody = $"File:{request.FileName} Rule:{request.RuleCode}\n{compactText}";
            userContent = textBody;
            promptCharEstimate = sysPrompt.Length + textBody.Length;
        }

        var payload = new
        {
            model,
            temperature = 0.0,
            max_tokens = ResolvedMaxOutputTokens,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = sysPrompt },
                new { role = "user", content = userContent }
            }
        };

        var client = CreateClient(settings);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };
        AttachOpenAiAuthHeader(httpRequest, settings.ApiKey, isAzure);

        using var response = await client.SendAsync(httpRequest, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        var usage = AiTokenOptimizer.ParseOpenAiOrOllamaUsage(doc.RootElement, promptCharEstimate, text?.Length ?? 64);
        var providerTag = isAzure ? $"azure-openai:{settings.AzureDeployment}" : $"openai-compatible:{model}";

        return FinalizeExternalResult(
            request,
            providerTag,
            text,
            usage,
            usedPdfTextCompaction: !isImage && PdfTextExtractor.IsPdf(request.ContentBytes, request.ContentType));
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
        var sysPrompt = BuildSystemPrompt(settings);

        var isImage = PdfTextExtractor.IsImageContentType(request.ContentType);
        var isPdf = !isImage && PdfTextExtractor.IsPdf(request.ContentBytes, request.ContentType);
        var compactText = isPdf
            ? PdfTextExtractor.ExtractCompactForLlm(request.ContentBytes, request.ContentType, ResolvedMaxTextChars)
            : string.Empty;
        var useTextFirstPdf = isPdf && compactText.Length >= ResolvedTextFirstPdfMinChars;

        var parts = new List<object>();
        int promptCharEstimate;

        if (useTextFirstPdf)
        {
            var combined = $"{sysPrompt}\nFile:{request.FileName} Rule:{request.RuleCode}\n{compactText}";
            parts.Add(new { text = combined });
            promptCharEstimate = combined.Length;
        }
        else
        {
            parts.Add(new { text = sysPrompt });
            promptCharEstimate = sysPrompt.Length + 1024;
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
        }

        var payload = new
        {
            contents = new[] { new { parts } },
            generationConfig = new
            {
                responseMimeType = "application/json",
                temperature = 0.0,
                maxOutputTokens = ResolvedMaxOutputTokens
            }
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

        var usage = AiTokenOptimizer.ParseGeminiUsage(doc.RootElement, promptCharEstimate, text?.Length ?? 64);
        return FinalizeExternalResult(request, $"gemini:{model}", text, usage, usedPdfTextCompaction: useTextFirstPdf);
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

        var sysPrompt = BuildSystemPrompt(settings);
        var blocks = new List<object>();
        var isImage = request.ContentBytes.Length > 0 && settings.AllowVision && PdfTextExtractor.IsImageContentType(request.ContentType);
        var isPdf = !isImage && request.ContentBytes.Length > 0 && PdfTextExtractor.IsPdf(request.ContentBytes, request.ContentType);
        var compactText = !isImage
            ? PdfTextExtractor.ExtractCompactForLlm(request.ContentBytes, request.ContentType, ResolvedMaxTextChars)
            : string.Empty;
        var useTextFirstPdf = isPdf && compactText.Length >= ResolvedTextFirstPdfMinChars;
        int promptCharEstimate;

        if (isImage)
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
            blocks.Add(new { type = "text", text = $"File:{request.FileName} Rule:{request.RuleCode}. Return ONLY JSON." });
            promptCharEstimate = sysPrompt.Length + 1100;
        }
        else if (isPdf && !useTextFirstPdf)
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
            blocks.Add(new { type = "text", text = $"File:{request.FileName} Rule:{request.RuleCode}. Return ONLY JSON." });
            promptCharEstimate = sysPrompt.Length + 1400;
        }
        else
        {
            var textPayload = $"File:{request.FileName} Rule:{request.RuleCode}\n{compactText}";
            blocks.Add(new { type = "text", text = textPayload });
            promptCharEstimate = sysPrompt.Length + textPayload.Length;
        }

        var payload = new
        {
            model,
            max_tokens = ResolvedMaxOutputTokens,
            temperature = 0.0,
            system = sysPrompt,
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
        var usage = AiTokenOptimizer.ParseAnthropicUsage(doc.RootElement, promptCharEstimate, text?.Length ?? 64);

        return FinalizeExternalResult(request, $"anthropic:{model}", text, usage, usedPdfTextCompaction: useTextFirstPdf);
    }

    private static string BuildOpenAiEndpointUrl(EffectiveAiSettings settings, bool isAzure)
    {
        var baseUrl = settings.Endpoint!.Trim().TrimEnd('/');
        if (isAzure)
        {
            var deployment = Uri.EscapeDataString(settings.AzureDeployment!.Trim());
            var apiVersion = Uri.EscapeDataString(string.IsNullOrWhiteSpace(settings.AzureApiVersion) ? "2024-10-21" : settings.AzureApiVersion.Trim());
            return $"{baseUrl}/openai/deployments/{deployment}/chat/completions?api-version={apiVersion}";
        }

        return baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                ? $"{baseUrl}/chat/completions"
                : $"{baseUrl}/v1/chat/completions";
    }

    private static void AttachOpenAiAuthHeader(HttpRequestMessage httpRequest, string? apiKey, bool isAzure)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        if (isAzure)
        {
            httpRequest.Headers.TryAddWithoutValidation("api-key", apiKey.Trim());
        }
        else
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }
    }

    private HttpClient CreateClient(EffectiveAiSettings settings)
    {
        var client = httpClientFactory.CreateClient("DocumentaAi");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 3, 120));
        return client;
    }
}
