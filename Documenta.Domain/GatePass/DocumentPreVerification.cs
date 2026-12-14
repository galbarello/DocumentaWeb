using Documenta.Infrastructure.Localization;
using Documenta.Infrastructure.Normalization;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed record DocumentPreVerificationRequest(
    Guid CredentialId,
    string TenantId,
    string RuleCode,
    string FileName,
    string ContentType,
    byte[] ContentBytes,
    string? SubmittedPolicyNumber,
    DateTimeOffset? SubmittedExpiresAtUtc,
    string? ExpectedSubjectLabel,
    string? ContentSha256Hex = null);

public sealed record DocumentPreVerificationResult(
    Guid CredentialId,
    string TenantId,
    string Provider,
    string? ExtractedPolicyNumber,
    string? ExtractedTaxId,
    DateTimeOffset? ExtractedExpiresAtUtc,
    IReadOnlyList<string> DetectedKeywords,
    double ConfidenceScore,
    IReadOnlyList<string> Mismatches,
    string Summary,
    DateTimeOffset AnalyzedAtUtc,
    int PromptTokens = 0,
    int CompletionTokens = 0,
    int EstimatedTokensSaved = 0,
    string OptimizationApplied = "none");

public interface IDocumentPreVerifier
{
    Task<DocumentPreVerificationResult> AnalyzeAsync(DocumentPreVerificationRequest request, CancellationToken ct = default);
}

public interface IDocumentPreVerificationStore
{
    Task SaveAsync(DocumentPreVerificationResult result, CancellationToken ct = default);
    Task<DocumentPreVerificationResult?> GetAsync(string tenantId, Guid credentialId, CancellationToken ct = default);
    Task<IReadOnlyList<DocumentPreVerificationResult>> GetAllForTenantAsync(string tenantId, CancellationToken ct = default);
}

public sealed class InMemoryDocumentPreVerificationStore : IDocumentPreVerificationStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(string TenantId, Guid CredentialId), DocumentPreVerificationResult> _results = [];

    public Task SaveAsync(DocumentPreVerificationResult result, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _results[(SlugNormalizer.Normalize(result.TenantId), result.CredentialId)] = result;
        }
        return Task.CompletedTask;
    }

    public Task<DocumentPreVerificationResult?> GetAsync(string tenantId, Guid credentialId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(_results.TryGetValue((SlugNormalizer.Normalize(tenantId), credentialId), out var r) ? r : null);
        }
    }

    public Task<IReadOnlyList<DocumentPreVerificationResult>> GetAllForTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            IReadOnlyList<DocumentPreVerificationResult> list = _results.Values
                .Where(r => string.Equals(r.TenantId, norm, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.AnalyzedAtUtc)
                .ToList();
            return Task.FromResult(list);
        }
    }
}

public sealed class MongoDocumentPreVerificationStore(IMongoDatabase database) : IDocumentPreVerificationStore
{
    private readonly IMongoCollection<PreVerifyDoc> _collection = database.GetCollection<PreVerifyDoc>("gp_preverifications");

    [BsonIgnoreExtraElements]
    private sealed class PreVerifyDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid CredentialId { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string Provider { get; set; } = string.Empty;
        public string? ExtractedPolicyNumber { get; set; }
        public string? ExtractedTaxId { get; set; }
        public DateTimeOffset? ExtractedExpiresAtUtc { get; set; }
        public List<string> DetectedKeywords { get; set; } = [];
        public double ConfidenceScore { get; set; }
        public List<string> Mismatches { get; set; } = [];
        public string Summary { get; set; } = string.Empty;
        public DateTimeOffset AnalyzedAtUtc { get; set; }
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int EstimatedTokensSaved { get; set; }
        public string OptimizationApplied { get; set; } = "none";

        public DocumentPreVerificationResult ToModel() =>
            new(CredentialId, TenantId, Provider, ExtractedPolicyNumber, ExtractedTaxId, ExtractedExpiresAtUtc,
                DetectedKeywords, ConfidenceScore, Mismatches, Summary, AnalyzedAtUtc,
                PromptTokens, CompletionTokens, EstimatedTokensSaved, OptimizationApplied ?? "none");
    }

    public async Task EnsureIndexesAsync(CancellationToken ct = default)
    {
        await _collection.Indexes.CreateOneAsync(
            new CreateIndexModel<PreVerifyDoc>(
                Builders<PreVerifyDoc>.IndexKeys.Ascending(x => x.TenantId).Descending(x => x.AnalyzedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_preverifications_tenant_analyzed" }),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task SaveAsync(DocumentPreVerificationResult result, CancellationToken ct = default)
    {
        var doc = new PreVerifyDoc
        {
            CredentialId = result.CredentialId,
            TenantId = SlugNormalizer.Normalize(result.TenantId),
            Provider = result.Provider,
            ExtractedPolicyNumber = result.ExtractedPolicyNumber,
            ExtractedTaxId = result.ExtractedTaxId,
            ExtractedExpiresAtUtc = result.ExtractedExpiresAtUtc,
            DetectedKeywords = [.. result.DetectedKeywords],
            ConfidenceScore = result.ConfidenceScore,
            Mismatches = [.. result.Mismatches],
            Summary = result.Summary,
            AnalyzedAtUtc = result.AnalyzedAtUtc,
            PromptTokens = result.PromptTokens,
            CompletionTokens = result.CompletionTokens,
            EstimatedTokensSaved = result.EstimatedTokensSaved,
            OptimizationApplied = result.OptimizationApplied
        };

        await _collection.ReplaceOneAsync(
            x => x.CredentialId == result.CredentialId,
            doc,
            new ReplaceOptions { IsUpsert = true },
            ct).ConfigureAwait(false);
    }

    public async Task<DocumentPreVerificationResult?> GetAsync(string tenantId, Guid credentialId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var doc = await _collection.Find(x => x.CredentialId == credentialId && x.TenantId == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToModel();
    }

    public async Task<IReadOnlyList<DocumentPreVerificationResult>> GetAllForTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var docs = await _collection.Find(x => x.TenantId == norm).SortByDescending(x => x.AnalyzedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToModel()).ToList();
    }
}

/// <summary>
/// Air-gap-safe deterministic local extractor for PDF/text compliance evidence.
/// Serves as both the default offline pre-verifier and the safe fallback when external LLM APIs are unconfigured.
/// </summary>
public sealed partial class LocalHeuristicPreVerifier : IDocumentPreVerifier
{
    private static readonly string[] KnownKeywords =
    [
        "work at height", "altura", "general liability", "responsabilidad civil",
        "automated ladder", "escalera", "load test", "prueba de carga",
        "insurance", "poliza", "póliza", "apolice", "apólice", "art", "certificate", "certificado", "operational",
        "no repetición", "no repeticion", "f.931", "f931", "f30-1", "f30", "ley 20.123", "subcontratación",
        "mutual", "pila", "repse", "32-d", "sctr", "fgts", "cnd", "esocial", "nr-35", "aso", "vtv", "rto", "sin multas"
    ];

    [GeneratedRegex(@"\b(?:POL|CERT|LT|ART|INS|F931|F30|REPSE|SCTR|PILA|CND)-[A-Z0-9-]{3,24}\b", RegexOptions.IgnoreCase)]
    private static partial Regex PolicyCodeRegex();

    [GeneratedRegex(@"\b(?:TAX-[0-9-]{5,20}|(?:20|23|27|30|33)-?\d{8}-?\d|\d{1,2}\.\d{3}\.\d{3}-[\dkK]|\d{2}\.\d{3}\.\d{3}/\d{4}-\d{2}|\d{3}\.\d{3}\.\d{3}-\d{2}|(?:10|15|17|20)\d{9})\b", RegexOptions.IgnoreCase)]
    private static partial Regex TaxIdRegex();

    [GeneratedRegex(@"\b(20\d{2})-(0[1-9]|1[0-2])-(0[1-9]|[12]\d|3[01])\b")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"\b(0[1-9]|[12]\d|3[01])/(0[1-9]|1[0-2])/(20\d{2})\b")]
    private static partial Regex EuDateRegex();

    public Task<DocumentPreVerificationResult> AnalyzeAsync(DocumentPreVerificationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = DateTimeOffset.UtcNow;

        var text = ExtractPrintableText(request.ContentBytes);
        var policyMatch = PolicyCodeRegex().Match(text);
        var extractedPolicy = policyMatch.Success ? policyMatch.Value.ToUpperInvariant() : null;

        var taxMatch = TaxIdRegex().Match(text);
        var extractedTaxId = NormalizeMatchedTaxId(taxMatch.Success ? taxMatch.Value : null);

        var detectedDates = new List<DateTimeOffset>();
        foreach (Match m in IsoDateRegex().Matches(text))
        {
            if (DateTimeOffset.TryParseExact(m.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
            {
                detectedDates.Add(dt);
            }
        }
        foreach (Match m in EuDateRegex().Matches(text))
        {
            if (DateTimeOffset.TryParseExact(m.Value, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
            {
                detectedDates.Add(dt);
            }
        }

        // If multiple dates appear (e.g. issued + expires), pick the latest date as the expiration candidate
        DateTimeOffset? extractedExpiry = detectedDates.Count > 0 ? detectedDates.Max() : null;

        var keywords = KnownKeywords
            .Where(k => text.Contains(k, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var mismatches = ComputeMismatches(request, extractedPolicy, extractedExpiry);

        double score = 0.25;
        if (extractedPolicy is not null)
        {
            score += 0.25;
        }
        if (extractedExpiry is not null)
        {
            score += 0.25;
        }
        if (extractedTaxId is not null)
        {
            score += 0.10;
        }
        if (keywords.Count > 0)
        {
            score += 0.15;
        }
        score = Math.Min(0.95, Math.Round(score, 2));

        var summary = mismatches.Count > 0
            ? $"AI Pre-Check flagged {mismatches.Count} mismatch(es) for human review (confidence {score:P0})."
            : extractedPolicy is not null || extractedExpiry is not null
                ? $"Extracted policy '{extractedPolicy ?? "n/a"}' and expiry '{extractedExpiry?.ToString("yyyy-MM-dd") ?? "n/a"}' with no detected conflicts (confidence {score:P0})."
                : "Binary/scanned image document without embedded text layer — manual human verification required.";

        return Task.FromResult(new DocumentPreVerificationResult(
            CredentialId: request.CredentialId,
            TenantId: SlugNormalizer.Normalize(request.TenantId),
            Provider: "heuristic-local",
            ExtractedPolicyNumber: extractedPolicy,
            ExtractedTaxId: extractedTaxId,
            ExtractedExpiresAtUtc: extractedExpiry,
            DetectedKeywords: keywords,
            ConfidenceScore: score,
            Mismatches: mismatches,
            Summary: summary,
            AnalyzedAtUtc: now));
    }

    public static List<string> ComputeMismatches(
        DocumentPreVerificationRequest request,
        string? extractedPolicy,
        DateTimeOffset? extractedExpiry)
    {
        var mismatches = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.SubmittedPolicyNumber)
            && !string.IsNullOrWhiteSpace(extractedPolicy)
            && !string.Equals(request.SubmittedPolicyNumber.Trim(), extractedPolicy.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add($"Policy number mismatch: submitted '{request.SubmittedPolicyNumber}' vs. extracted '{extractedPolicy}'.");
        }

        if (request.SubmittedExpiresAtUtc is not null
            && extractedExpiry is not null
            && Math.Abs((request.SubmittedExpiresAtUtc.Value.Date - extractedExpiry.Value.Date).TotalDays) >= 1)
        {
            mismatches.Add($"Expiry date mismatch: submitted '{request.SubmittedExpiresAtUtc.Value:yyyy-MM-dd}' vs. extracted '{extractedExpiry.Value:yyyy-MM-dd}'.");
        }

        if (extractedExpiry is not null && extractedExpiry.Value <= DateTimeOffset.UtcNow)
        {
            mismatches.Add($"Extracted document date '{extractedExpiry.Value:yyyy-MM-dd}' is already expired.");
        }

        return mismatches;
    }

    private static string? NormalizeMatchedTaxId(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var upper = candidate.Trim().ToUpperInvariant();
        if (upper.StartsWith("TAX-", StringComparison.Ordinal))
        {
            return upper;
        }

        foreach (var cc in LatamTaxIdValidator.SupportedCountries)
        {
            var res = LatamTaxIdValidator.Validate(cc, upper);
            if (res.IsValid)
            {
                return res.Formatted;
            }
        }

        return upper;
    }

    private static string ExtractPrintableText(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        var raw = Encoding.UTF8.GetString(bytes);
        var sb = new StringBuilder(Math.Min(raw.Length, 32768));
        foreach (var ch in raw.Take(32768))
        {
            if (ch is '\r' or '\n' or '\t' || (ch >= 32 && ch <= 126) || (ch >= 160 && ch <= 255))
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append(' ');
            }
        }

        return sb.ToString();
    }
}
