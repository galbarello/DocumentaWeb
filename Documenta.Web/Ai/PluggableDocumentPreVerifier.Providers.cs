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

}
