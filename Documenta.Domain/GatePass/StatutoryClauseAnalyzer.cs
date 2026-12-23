using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Documenta.Infrastructure.Localization;

namespace Documenta.Domain.GatePass;

public sealed record StatutoryClauseReport(
    string CountryCode,
    string? DocumentType,
    bool NoRepetitionClause,
    bool NoFinesStatement,
    bool HostTaxIdMatched,
    string? BillingPeriod,
    IReadOnlyList<string> TaxIdsFound,
    IReadOnlyList<string> Findings,
    bool PositiveComplianceStatement = false)
{
    public bool IsClean => Findings.Count == 0;
}

/// <summary>
/// Deterministic (zero-token) verifier for LATAM statutory clauses & compliance documents:
/// Southern Cone (AR "Cláusula de No Repetición" & ARCA F.931; CL F30 / F30-1 "sin multas")
/// and Wave 2 Nearshoring & Andean (MX REPSE, SAT 32-D, IMSS/SUA, DC-3; CO ARL, PILA, Res. 4272; PE SCTR, PLAME, EMO).
/// </summary>
public static partial class StatutoryClauseAnalyzer
{
    private static readonly string[] SpanishMonths =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    [GeneratedRegex(@"\b(?:20|23|24|27|30|33|34)-?\d{8}-?\d\b")]
    private static partial Regex ArCuitRegex();

    [GeneratedRegex(@"\b\d{1,2}\.?\d{3}\.?\d{3}-[\dkK]\b")]
    private static partial Regex ClRutRegex();

    [GeneratedRegex(@"\b[A-Za-z&Ññ]{3,4}\d{6}[A-Za-z0-9]{3}\b")]
    private static partial Regex MxRfcRegex();

    [GeneratedRegex(@"\b\d{1,3}(?:\.?\d{3}){2,3}-?\d\b")]
    private static partial Regex CoNitRegex();

    [GeneratedRegex(@"\b(?:10|15|17|20)\d{9}\b")]
    private static partial Regex PeRucRegex();

    [GeneratedRegex(@"periodo\s*(?:fiscal|de|devengado)?\s*:?\s*(0[1-9]|1[0-2])\s*[/-]\s*(20\d{2})\b")]
    private static partial Regex PeriodMonthYearRegex();

    [GeneratedRegex(@"periodo\s*(?:fiscal|de|devengado)?\s*:?\s*(20\d{2})\s*[/-]?\s*(0[1-9]|1[0-2])\b")]
    private static partial Regex PeriodYearMonthRegex();

    [GeneratedRegex(@"(?:periodo|mes)\s*(?:de)?\s*:?\s*(enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|octubre|noviembre|diciembre)\s*(?:de|del)?\s*(20\d{2})\b")]
    private static partial Regex PeriodMonthNameRegex();

    public static StatutoryClauseReport Analyze(
        string countryCode,
        string text,
        string? hostTaxId,
        string? expectedPeriod = null,
        string? ruleCode = null)
    {
        var cc = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        var folded = Fold(text ?? string.Empty);

        var noRepetition = folded.Contains("no repeticion", StringComparison.Ordinal);
        var noFines = folded.Contains("sin multas", StringComparison.Ordinal)
            || folded.Contains("no registra multas", StringComparison.Ordinal)
            || folded.Contains("no registra deudas", StringComparison.Ordinal)
            || folded.Contains("cumplimiento de obligaciones previsionales", StringComparison.Ordinal);
        var positiveCompliance = HasPositiveCompliance(folded);

        var docType = DetectDocumentType(cc, folded, noRepetition);
        var taxIds = ExtractTaxIds(cc, text ?? string.Empty);
        var hostMatched = HostMatches(cc, hostTaxId, taxIds);
        var period = DetectPeriod(folded);

        var findings = new List<string>();
        var rule = (ruleCode ?? string.Empty).ToUpperInvariant();

        if (rule.Contains("NOREP", StringComparison.Ordinal) && !noRepetition)
        {
            findings.Add("no-repetition-clause-missing: document lacks a 'Cláusula de No Repetición' naming the host company.");
        }

        if (rule.Contains("F30-1", StringComparison.Ordinal) && !noFines)
        {
            findings.Add("no-fines-statement-missing: F30-1 lacks a 'sin multas / cumplimiento previsional' statement.");
        }

        ApplyWave2RuleChecks(rule, folded, positiveCompliance, findings);

        if (!string.IsNullOrWhiteSpace(hostTaxId) && !hostMatched)
        {
            findings.Add($"host-tax-id-not-found: host company ID '{hostTaxId}' does not appear in the document.");
        }

        if (!string.IsNullOrWhiteSpace(expectedPeriod))
        {
            if (period is null)
            {
                findings.Add($"billing-period-not-found: could not read a billing period; expected '{expectedPeriod}'.");
            }
            else if (!string.Equals(period, expectedPeriod.Trim(), StringComparison.Ordinal))
            {
                findings.Add($"billing-period-mismatch: document period '{period}' vs expected '{expectedPeriod}'.");
            }
        }

        return new StatutoryClauseReport(cc, docType, noRepetition, noFines, hostMatched, period, taxIds, findings, positiveCompliance);
    }

    private static bool HasPositiveCompliance(string folded) =>
        folded.Contains("sentido positivo", StringComparison.Ordinal)
        || folded.Contains("opinion positiva", StringComparison.Ordinal)
        || folded.Contains("sin adeudos", StringComparison.Ordinal)
        || folded.Contains("pila pagada", StringComparison.Ordinal)
        || folded.Contains("planilla pagada", StringComparison.Ordinal)
        || folded.Contains("estado pagado", StringComparison.Ordinal)
        || folded.Contains("apto sin restricciones", StringComparison.Ordinal)
        || folded.Contains("resultado: apto", StringComparison.Ordinal)
        || folded.Contains("condicion: apto", StringComparison.Ordinal);

    private static void ApplyWave2RuleChecks(string rule, string folded, bool positiveCompliance, List<string> findings)
    {
        if (rule.Contains("REPSE", StringComparison.Ordinal)
            && !folded.Contains("repse", StringComparison.Ordinal))
        {
            findings.Add("repse-registration-missing: document lacks a STPS REPSE registration reference.");
        }

        if (rule.Contains("32D", StringComparison.Ordinal) && !positiveCompliance)
        {
            findings.Add("sat-32d-positive-opinion-missing: Opinión de Cumplimiento 32-D must indicate 'sentido positivo'.");
        }

        if (rule.Contains("PILA", StringComparison.Ordinal)
            && !positiveCompliance
            && !folded.Contains("pagada", StringComparison.Ordinal)
            && !folded.Contains("liquidada", StringComparison.Ordinal))
        {
            findings.Add("pila-payment-confirmation-missing: PILA filing lacks paid/settled confirmation.");
        }

        if (rule.Contains("EMO", StringComparison.Ordinal)
            && !folded.Contains("apto", StringComparison.Ordinal))
        {
            findings.Add("emo-fitness-verdict-missing: Occupational Medical Exam (EMO) lacks an 'APTO' fitness verdict.");
        }
    }

    private static readonly (string Country, string DocType, string[] Keywords)[] DocTypeRules =
    [
        ("MX", "REPSE", ["repse"]),
        ("MX", "SAT-32D", ["32-d", "32d"]),
        ("MX", "IMSS-SUA", ["sua", "imss"]),
        ("MX", "DC-3", ["dc-3", "dc3", "nom-009"]),
        ("CO", "PILA", ["pila"]),
        ("CO", "ALTURAS-4272", ["4272", "trabajo seguro en alturas"]),
        ("CO", "ARL", ["arl"]),
        ("PE", "SCTR", ["sctr"]),
        ("PE", "PLAME", ["plame", "t-registro"]),
        ("PE", "EMO", ["emo", "examen medico ocupacional"]),
        ("CL", "F30-1", ["f30-1"]),
        ("AR", "F931", ["f.931", "f931", "formulario 931"]),
        ("CL", "F30", ["f30"])
    ];

    private static string? DetectDocumentType(string cc, string folded, bool noRepetition)
    {
        foreach (var (country, docType, keywords) in DocTypeRules)
        {
            if ((string.IsNullOrEmpty(cc) || cc == country || keywords.Any(k => folded.Contains(k, StringComparison.Ordinal)))
                && keywords.Any(k => folded.Contains(k, StringComparison.Ordinal)))
            {
                return docType;
            }
        }

        return noRepetition ? "NO-REPETICION" : null;
    }

    private static List<string> ExtractTaxIds(string cc, string text)
    {
        var regex = cc switch
        {
            "AR" => ArCuitRegex(),
            "CL" => ClRutRegex(),
            "MX" => MxRfcRegex(),
            "CO" => CoNitRegex(),
            "PE" => PeRucRegex(),
            _ => null
        };
        var found = new List<string>();
        if (regex is null)
        {
            return found;
        }

        foreach (Match m in regex.Matches(text))
        {
            var res = LatamTaxIdValidator.Validate(cc, m.Value);
            if (res.IsValid && !found.Contains(res.Normalized, StringComparer.Ordinal))
            {
                found.Add(res.Normalized);
            }
        }

        return found;
    }

    private static bool HostMatches(string cc, string? hostTaxId, List<string> found)
    {
        if (string.IsNullOrWhiteSpace(hostTaxId))
        {
            return false;
        }

        var res = LatamTaxIdValidator.Validate(cc, hostTaxId);
        return res.IsValid && found.Contains(res.Normalized, StringComparer.Ordinal);
    }

    private static string? DetectPeriod(string folded)
    {
        var m1 = PeriodMonthYearRegex().Match(folded);
        if (m1.Success)
        {
            return $"{m1.Groups[2].Value}-{m1.Groups[1].Value}";
        }

        var m2 = PeriodYearMonthRegex().Match(folded);
        if (m2.Success)
        {
            return $"{m2.Groups[1].Value}-{m2.Groups[2].Value}";
        }

        var m3 = PeriodMonthNameRegex().Match(folded);
        if (m3.Success)
        {
            var idx = Array.IndexOf(SpanishMonths, m3.Groups[1].Value) + 1;
            return $"{m3.Groups[2].Value}-{idx.ToString("00", CultureInfo.InvariantCulture)}";
        }

        return null;
    }

    private static string Fold(string input)
    {
        var decomposed = input.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
