using Documenta.Domain.GatePass;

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
    public bool EnableLocalTierZeroShortCircuit { get; set; } = true;
    public double LocalShortCircuitConfidenceThreshold { get; set; } = 0.88;
    public bool EnableSha256ContentCache { get; set; } = true;
    public int CacheTtlDays { get; set; } = 30;
    public int MaxExtractedTextChars { get; set; } = 3500;
    public int MaxOutputTokens { get; set; } = 256;
    public int TextFirstPdfMinChars { get; set; } = 120;
    public long MonthlyTokenBudgetPerTenant { get; set; }
    public string PlatformManagedGeminiApiKey { get; set; } = string.Empty;
    public string PlatformManagedGeminiModel { get; set; } = "gemini-2.5-flash";
    public string PlatformManagedProvider { get; set; } = "OpenAiCompatible";
    public string PlatformManagedEndpoint { get; set; } = "https://openrouter.ai/api/v1";
    public string PlatformManagedApiKey { get; set; } = string.Empty;
    public string PlatformManagedModel { get; set; } = "google/gemini-2.5-flash";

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
    DateTimeOffset? UpdatedAtUtc,
    long MonthlyTokenBudget = 0);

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
    string? CustomInstructions = null,
    long MonthlyTokenBudget = 0);

public sealed record AiConnectionTestResult(
    bool Success,
    string Provider,
    string Model,
    long LatencyMs,
    string? ExtractedPolicyNumber,
    string? ExtractedTaxId,
    DateTimeOffset? ExtractedExpiresAtUtc,
    string? ErrorMessage);

