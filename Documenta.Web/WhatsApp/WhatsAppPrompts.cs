using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Documenta.Domain.GatePass;
using Documenta.Web.Ai;

namespace Documenta.Web;

public sealed record WhatsAppDocumentHint(
    WhatsAppRuleOption? MatchedRule,
    string? PolicyNumber,
    DateTimeOffset? ExpiresAtUtc,
    string? BillingPeriod);

/// <summary>Zero-token deterministic hint detector and localized prompt formatter for WhatsApp uploads.</summary>
public static partial class WhatsAppPrompts
{
    [GeneratedRegex(@"\b(?:POL|CERT|LT|ART|INS|F931|F30|REPSE|SCTR|PILA|CND)-[A-Z0-9-]{3,24}\b", RegexOptions.IgnoreCase)]
    private static partial Regex PolicyRegex();

    [GeneratedRegex(@"^(20\d{2})-(0[1-9]|1[0-2])$")]
    private static partial Regex BillingPeriodInputRegex();

    public static WhatsAppDocumentHint InspectDocument(
        byte[] bytes,
        string contentType,
        IReadOnlyList<WhatsAppRuleOption> rules)
    {
        var text = PdfTextExtractor.ExtractText(bytes, contentType);
        if (string.IsNullOrWhiteSpace(text))
        {
            return new WhatsAppDocumentHint(null, null, null, null);
        }

        var arReport = StatutoryClauseAnalyzer.Analyze("AR", text, hostTaxId: null);
        var clReport = StatutoryClauseAnalyzer.Analyze("CL", text, hostTaxId: null);
        var docType = clReport.DocumentType is "F30-1" or "F30" ? clReport.DocumentType : arReport.DocumentType;
        var period = arReport.BillingPeriod ?? clReport.BillingPeriod;

        var policyMatch = PolicyRegex().Match(text);
        var policy = policyMatch.Success ? policyMatch.Value.ToUpperInvariant() : null;
        var expiry = ExtractLatestFutureDate(text);
        var matchedRule = MatchRuleByDocType(docType, text, rules);

        return new WhatsAppDocumentHint(matchedRule, policy, expiry, period);
    }

    private static WhatsAppRuleOption? MatchRuleByDocType(
        string? docType,
        string text,
        IReadOnlyList<WhatsAppRuleOption> rules)
    {
        if (docType == "F30-1")
        {
            return rules.FirstOrDefault(r => r.RuleCode.Contains("F30-1", StringComparison.OrdinalIgnoreCase));
        }

        if (docType == "F30")
        {
            return rules.FirstOrDefault(r =>
                r.RuleCode.Contains("F30", StringComparison.OrdinalIgnoreCase)
                && !r.RuleCode.Contains("F30-1", StringComparison.OrdinalIgnoreCase));
        }

        if (docType == "F931")
        {
            return rules.FirstOrDefault(r => r.RuleCode.Contains("F931", StringComparison.OrdinalIgnoreCase));
        }

        if (docType == "NO-REPETICION")
        {
            return rules.FirstOrDefault(r => r.RuleCode.Contains("NOREP", StringComparison.OrdinalIgnoreCase));
        }

        return rules.FirstOrDefault(r => text.Contains(r.RuleCode, StringComparison.OrdinalIgnoreCase));
    }

    private static DateTimeOffset? ExtractLatestFutureDate(string text)
    {
        var dates = new List<DateTimeOffset>();
        foreach (var token in text.Split([' ', '\r', '\n', '\t', ',', ';', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryParseDateToken(token.Trim('.', ':'), out var dt) && dt > DateTimeOffset.UtcNow)
            {
                dates.Add(dt);
            }
        }

        return dates.Count > 0 ? dates.Max() : null;
    }

    public static bool IsCancel(string? text)
    {
        var t = (text ?? string.Empty).Trim().ToLowerInvariant();
        return t is "cancelar" or "cancel" or "salir" or "sair";
    }

    public static bool TryParseChoice(string? text, int max, out int index)
    {
        index = -1;
        if (!int.TryParse((text ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            || n < 1 || n > max)
        {
            return false;
        }

        index = n - 1;
        return true;
    }

    public static bool TryParseDateToken(string? raw, out DateTimeOffset date)
    {
        var s = (raw ?? string.Empty).Trim();
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "dd-MM-yyyy"];
        return DateTimeOffset.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date);
    }

    public static bool TryParseBillingPeriod(string? raw, out string period)
    {
        var s = (raw ?? string.Empty).Trim();
        if (BillingPeriodInputRegex().IsMatch(s))
        {
            period = s;
            return true;
        }

        if (s.Length == 7 && s[2] == '/'
            && int.TryParse(s[..2], NumberStyles.None, CultureInfo.InvariantCulture, out var mm) && mm is >= 1 and <= 12
            && int.TryParse(s[3..], NumberStyles.None, CultureInfo.InvariantCulture, out var yy) && yy is >= 2020 and <= 2099)
        {
            period = $"{yy:0000}-{mm:00}";
            return true;
        }

        period = string.Empty;
        return false;
    }

    public static string NoRulesText(string locale) => locale switch
    {
        "pt" => "Nenhuma regra de conformidade aplicável foi encontrada para sua empresa.",
        "en" => "No applicable compliance rules were found for your organization.",
        _ => "No se encontraron reglas de cumplimiento aplicables para tu empresa."
    };

    public static string NoSubjectsText(string locale, RuleSubjectScope scope) => (locale, scope) switch
    {
        ("pt", RuleSubjectScope.Equipment) => "Nenhum equipamento cadastrado. Cadastre-o no portal primeiro.",
        ("en", RuleSubjectScope.Equipment) => "No registered equipment found. Register it in the portal first.",
        (_, RuleSubjectScope.Equipment) => "No hay equipos registrados. Registralo primero en el portal.",
        ("pt", _) => "Nenhum trabalhador cadastrado. Cadastre-o no portal primeiro.",
        ("en", _) => "No registered workers found. Register them in the portal first.",
        _ => "No hay trabajadores registrados. Registralos primero en el portal."
    };

    public static string CancelledText(string locale) => locale switch
    {
        "pt" => "Envio cancelado.",
        "en" => "Upload cancelled.",
        _ => "Carga cancelada."
    };

    public static string ExpiredSessionText(string locale) => locale switch
    {
        "pt" => "Sessão expirada (30 min). Reenvie o arquivo para iniciar novamente.",
        "en" => "Session expired (30 min). Please resend the file to start again.",
        _ => "Sesión expirada (30 min). Reenviá el archivo para comenzar de nuevo."
    };

    public static string InvalidCancelledText(string locale) => locale switch
    {
        "pt" => "Opção inválida repetida. Envio cancelado; reenvie o arquivo quando quiser.",
        "en" => "Repeated invalid input. Upload cancelled; resend the file whenever you are ready.",
        _ => "Opción inválida repetida. Carga cancelada; reenviá el archivo cuando quieras."
    };

    public static string InvalidRepromptPrefix(string locale) => locale switch
    {
        "pt" => "Entrada inválida. Tente novamente ou digite CANCELAR.\n",
        "en" => "Invalid input. Try again or reply CANCEL.\n",
        _ => "Entrada inválida. Intentá de nuevo o escribí CANCELAR.\n"
    };

    public static string HintConfirmPrompt(string locale, WhatsAppRuleOption rule, string? period)
    {
        var detail = string.IsNullOrWhiteSpace(period) ? rule.DisplayName : $"{rule.DisplayName} ({period})";
        return locale switch
        {
            "pt" => $"Detectei *{detail}*. Confirmar?\n1) Sim\n2) Escolher outra regra\n(ou CANCELAR)",
            "en" => $"Detected *{detail}*. Confirm?\n1) Yes\n2) Pick another rule\n(or CANCEL)",
            _ => $"Detecté *{detail}*. ¿Confirmás?\n1) Sí\n2) Elegir otra regla\n(o CANCELAR)"
        };
    }

    public static string RuleMenuPrompt(string locale, IReadOnlyList<WhatsAppRuleOption> rules)
    {
        var sb = new StringBuilder();
        sb.AppendLine(locale switch
        {
            "pt" => "Escolha a regra para este documento (responda com o número ou CANCELAR):",
            "en" => "Choose the rule for this document (reply with the number or CANCEL):",
            _ => "Elegí la regla para este documento (respondé con el número o CANCELAR):"
        });
        for (var i = 0; i < rules.Count; i++)
        {
            var tag = rules[i].IsPending ? "[!] " : string.Empty;
            sb.AppendLine(CultureInfo.InvariantCulture, $"{i + 1}) {tag}{rules[i].DisplayName} ({rules[i].RuleCode})");
        }

        return sb.ToString().TrimEnd();
    }

    public static string SubjectMenuPrompt(string locale, RuleSubjectScope scope, IReadOnlyList<WhatsAppSubjectOption> subjects)
    {
        var sb = new StringBuilder();
        sb.AppendLine((locale, scope) switch
        {
            ("pt", RuleSubjectScope.Equipment) => "Escolha o equipamento (número, série ou CANCELAR):",
            ("en", RuleSubjectScope.Equipment) => "Choose the equipment (number, serial or CANCEL):",
            (_, RuleSubjectScope.Equipment) => "Elegí el equipo (número, serie o CANCELAR):",
            ("pt", _) => "Escolha o trabalhador (número, documento ou CANCELAR):",
            ("en", _) => "Choose the worker (number, ID document or CANCEL):",
            _ => "Elegí el trabajador (número, DNI/RUT o CANCELAR):"
        });
        for (var i = 0; i < subjects.Count; i++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"{i + 1}) {subjects[i].Label} ({subjects[i].Code})");
        }

        return sb.ToString().TrimEnd();
    }

    public static string DatesPrompt(string locale, WhatsAppRuleOption rule, string defaultPeriod, DateTimeOffset? detectedExpiry)
    {
        if (rule.Periodicity == RulePeriodicity.MonthlyRolling)
        {
            return locale switch
            {
                "pt" => $"Informe o período AAAA-MM para *{rule.DisplayName}* ou responda *1* para usar {defaultPeriod}:",
                "en" => $"Reply with period YYYY-MM for *{rule.DisplayName}* or *1* to use {defaultPeriod}:",
                _ => $"Indicá el período AAAA-MM para *{rule.DisplayName}* o respondé *1* para usar {defaultPeriod}:"
            };
        }

        if (detectedExpiry is not null)
        {
            var d = detectedExpiry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return locale switch
            {
                "pt" => $"Informe o vencimento (DD/MM/AAAA) ou responda *1* para usar {d}:",
                "en" => $"Reply with expiry date (YYYY-MM-DD) or *1* to use {d}:",
                _ => $"Indicá el vencimiento (DD/MM/AAAA) o respondé *1* para usar {d}:"
            };
        }

        return locale switch
        {
            "pt" => "Informe a data de vencimento do documento (DD/MM/AAAA ou AAAA-MM-DD):",
            "en" => "Reply with the document expiry date (YYYY-MM-DD or DD/MM/YYYY):",
            _ => "Indicá la fecha de vencimiento del documento (DD/MM/AAAA o AAAA-MM-DD):"
        };
    }

    public static string SubmittedSummaryText(
        string locale,
        WhatsAppRuleOption rule,
        string? period,
        DateTimeOffset? expiresAtUtc,
        DocumentPreVerificationResult precheck)
    {
        var qualifier = !string.IsNullOrWhiteSpace(period)
            ? $" ({period})"
            : expiresAtUtc is not null
                ? $" (exp. {expiresAtUtc.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})"
                : string.Empty;

        var clean = precheck.Mismatches.Count == 0;
        var issues = clean ? string.Empty : string.Join("; ", precheck.Mismatches.Take(2));
        return locale switch
        {
            "pt" => clean
                ? $"Recebido: {rule.DisplayName}{qualifier}. Pré-verificação: sem observações. Pendente de aprovação do anfitrião."
                : $"Recebido: {rule.DisplayName}{qualifier}. Pré-verificação apontou {precheck.Mismatches.Count} observação(ões): {issues}. Pendente de revisão do anfitrião.",
            "en" => clean
                ? $"Received: {rule.DisplayName}{qualifier}. Pre-check: no issues found. Pending host reviewer approval."
                : $"Received: {rule.DisplayName}{qualifier}. Pre-check flagged {precheck.Mismatches.Count} issue(s): {issues}. Pending host reviewer approval.",
            _ => clean
                ? $"Recibido: {rule.DisplayName}{qualifier}. Pre-chequeo: sin observaciones. Pendiente de revisión del anfitrión."
                : $"Recibido: {rule.DisplayName}{qualifier}. Pre-chequeo con {precheck.Mismatches.Count} observación(es): {issues}. Pendiente de revisión del anfitrión."
        };
    }
}
