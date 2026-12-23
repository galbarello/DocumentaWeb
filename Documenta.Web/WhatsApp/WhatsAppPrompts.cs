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

        string? docType = null;
        string? period = null;
        foreach (var cc in new[] { "CL", "AR", "MX", "CO", "PE" })
        {
            var report = StatutoryClauseAnalyzer.Analyze(cc, text, hostTaxId: null);
            docType ??= report.DocumentType;
            period ??= report.BillingPeriod;
        }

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

        if (docType is not null)
        {
            var token = docType switch
            {
                "SAT-32D" => "32D",
                "IMSS-SUA" => "SUA",
                "DC-3" => "DC3",
                "ALTURAS-4272" => "4272",
                _ => docType
            };
            var byType = rules.FirstOrDefault(r => r.RuleCode.Contains(token, StringComparison.OrdinalIgnoreCase));
            if (byType is not null)
            {
                return byType;
            }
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

    public const string WaiverRequestButtonId = "waiver:72h";
    public const string WaiverSkipButtonId = "waiver:skip";

    public static bool IsWaiverEscalationConfirm(string? text)
    {
        var t = (text ?? string.Empty).Trim().ToLowerInvariant();
        return t is "1" or WaiverRequestButtonId or "waiver" or "excepcion" or "excepción" or "excecao" or "exceção" or "si" or "sí" or "sim" or "yes";
    }

    public static bool IsWaiverEscalationSkip(string? text)
    {
        var t = (text ?? string.Empty).Trim().ToLowerInvariant();
        return t is "2" or WaiverSkipButtonId or "no" or "nao" or "não" or "skip" or "omitir" or "esperar";
    }

    public static IReadOnlyList<WhatsAppReplyButton> WaiverEscalationButtons(string locale) => locale switch
    {
        "pt" => [new(WaiverRequestButtonId, "Pedir exceção 72h"), new(WaiverSkipButtonId, "Aguardar revisão")],
        "en" => [new(WaiverRequestButtonId, "Request 72h waiver"), new(WaiverSkipButtonId, "Wait for review")],
        _ => [new(WaiverRequestButtonId, "Pedir excepción 72h"), new(WaiverSkipButtonId, "Esperar revisión")]
    };

    public static string WaiverEscalationOfferText(
        string locale,
        WhatsAppRuleOption rule,
        string? period,
        DateTimeOffset? expiresAtUtc,
        DocumentPreVerificationResult precheck)
    {
        var summary = SubmittedSummaryText(locale, rule, period, expiresAtUtc, precheck);
        var cta = locale switch
        {
            "pt" => "\nPrecisa liberar a portaria agora? Toque no botão ou responda *1* para solicitar *Exceção de Emergência de 72h* ao HostAdmin (ou *2* para aguardar revisão normal).",
            "en" => "\nNeed gate entry urgently? Tap the button or reply *1* to request a *72h Emergency Waiver* from HostAdmin (or *2* to wait for normal review).",
            _ => "\n¿Necesitás ingresar en garita ahora? Tocá el botón o respondé *1* para solicitar una *Excepción de Emergencia de 72h* al HostAdmin (o *2* para esperar revisión normal)."
        };
        return summary + cta;
    }

    public static string WaiverEscalationRepromptText(string locale, WhatsAppRuleOption rule) => locale switch
    {
        "pt" => $"Responda *1* para solicitar Exceção de Emergência de 72h para *{rule.DisplayName}*, ou *2* para aguardar revisão normal.",
        "en" => $"Reply *1* to request a 72h Emergency Waiver for *{rule.DisplayName}*, or *2* to wait for normal review.",
        _ => $"Respondé *1* para solicitar Excepción de Emergencia de 72h para *{rule.DisplayName}*, o *2* para esperar revisión normal."
    };

    public static string WaiverRequestedConfirmationText(string locale, EmergencyWaiverRequest req)
    {
        var shortId = req.Id.ToString("N")[..8].ToUpperInvariant();
        return locale switch
        {
            "pt" => $"Solicitação de exceção de {req.RequestedHours}h enviada (#{shortId}) para *{req.RuleDisplayName}* ({req.SubjectLabel}). O HostAdmin foi notificado e avisaremos aqui assim que aprovar ou negar.",
            "en" => $"{req.RequestedHours}h emergency waiver request sent (#{shortId}) for *{req.RuleDisplayName}* ({req.SubjectLabel}). HostAdmin has been alerted and we will notify you here once approved or denied.",
            _ => $"Solicitud de excepción de {req.RequestedHours}h enviada (#{shortId}) para *{req.RuleDisplayName}* ({req.SubjectLabel}). El HostAdmin fue notificado y te avisamos por acá apenas la apruebe o rechace."
        };
    }

    public static string WaiverSkippedText(string locale) => locale switch
    {
        "pt" => "Entendido. O documento segue na fila normal de revisão do anfitrião.",
        "en" => "Understood. The document remains in the host's normal review queue.",
        _ => "Entendido. El documento queda en la fila normal de revisión del anfitrión."
    };

    public static string WhatsAppEntitlementQuotaText(string locale, string portalUrl) => locale switch
    {
        "pt" => $"Limite mensal de conversas do WhatsApp ou período piloto atingido para este cliente. Envie seus documentos diretamente pelo portal: {portalUrl}",
        "en" => $"Monthly WhatsApp conversation quota or pilot period reached for this tenant. Please upload your documents directly in the portal: {portalUrl}",
        _ => $"Se alcanzó el cupo mensual de WhatsApp o finalizó el piloto para este cliente. Cargá tus documentos directamente en el portal: {portalUrl}"
    };

    public static string SensitivePiiLinkOnlyText(string locale, string portalUrl) => locale switch
    {
        "pt" => $"Política de privacidade (LGPD): exames médicos (EMO), folhas de pagamento ou anexos sensíveis não são recebidos pelo WhatsApp. Envie com segurança pelo portal criptografado: {portalUrl}",
        "en" => $"Privacy policy (Sensitive PII Link-Only): medical exams (EMO), payrolls, or restricted files are not accepted via WhatsApp. Please upload securely in the encrypted portal: {portalUrl}",
        _ => $"Política de privacidad (Ley 25.326 / Ley 21.719): los exámenes médicos (EMO), liquidaciones/F.931 o archivos sensibles no se reciben por WhatsApp. Cargalos de forma segura en el portal cifrado: {portalUrl}"
    };

    public static string WaiverResolutionText(string locale, bool approved, string title, string message) => (locale, approved) switch
    {
        ("pt", true) => $"Exceção de emergência APROVADA: {title}. {message}",
        ("pt", false) => $"Exceção de emergência NEGADA: {title}. {message}",
        ("en", true) => $"Emergency waiver APPROVED: {title}. {message}",
        ("en", false) => $"Emergency waiver DENIED: {title}. {message}",
        (_, true) => $"Excepción de emergencia APROBADA: {title}. {message}",
        (_, false) => $"Excepción de emergencia RECHAZADA: {title}. {message}"
    };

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
