using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Documenta.Domain.GatePass;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Web;

public enum WhatsAppIntent { Help, Status, Qr, DueDates, Unknown }

public interface IWhatsAppSender
{
    Task SendTextAsync(string toPhone, string text, CancellationToken ct = default);
}

public sealed class LoggingWhatsAppSender(ILogger<LoggingWhatsAppSender> logger) : IWhatsAppSender
{
    public Task SendTextAsync(string toPhone, string text, CancellationToken ct = default)
    {
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("WhatsApp outbound (not configured, logged only) to {Phone}: {Length} chars", toPhone, text.Length);
        }
        return Task.CompletedTask;
    }
}

public sealed class CloudApiWhatsAppSender(HttpClient http, string phoneNumberId, string accessToken) : IWhatsAppSender
{
    public async Task SendTextAsync(string toPhone, string text, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://graph.facebook.com/v21.0/{phoneNumberId}/messages");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var payload = JsonSerializer.Serialize(new
        {
            messaging_product = "whatsapp",
            to = toPhone,
            type = "text",
            text = new { body = text }
        });
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }
}

/// <summary>Zero-token deterministic command shortcuts and HMAC verification for the WhatsApp Business webhook.</summary>
public static class WhatsAppConcierge
{
    public static bool VerifySignature(string appSecret, byte[] body, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(appSecret) || string.IsNullOrWhiteSpace(signatureHeader)
            || !signatureHeader.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
        byte[] provided;
        try
        {
            provided = Convert.FromHexString(signatureHeader["sha256=".Length..]);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    public static WhatsAppIntent Route(string? text)
    {
        var t = (text ?? string.Empty).Trim().ToLowerInvariant();
        if (t.Length == 0)
        {
            return WhatsAppIntent.Unknown;
        }

        if (ContainsAny(t, "qr", "pase", "acceso", "acesso", "gatepass", "pass"))
        {
            return WhatsAppIntent.Qr;
        }

        if (ContainsAny(t, "vence", "venc", "due", "f931", "f.931", "f30", "recordatorio", "reminder", "lembrete"))
        {
            return WhatsAppIntent.DueDates;
        }

        if (ContainsAny(t, "estado", "status", "situac", "situaç", "pago", "pagamento", "payment"))
        {
            return WhatsAppIntent.Status;
        }

        return ContainsAny(t, "ayuda", "help", "ajuda", "hola", "hello", "oi", "menu", "menú")
            ? WhatsAppIntent.Help
            : WhatsAppIntent.Unknown;
    }

    public static string HelpText(string locale) => locale switch
    {
        "pt" => "Documenta GatePass. Responda: ESTADO (situação e pagamento), VENCIMENTOS (prazos F.931/F30), QR (seu acesso).",
        "en" => "Documenta GatePass. Reply: STATUS (compliance and payment), DUE (monthly deadlines), QR (your access pass).",
        _ => "Documenta GatePass. Responde: ESTADO (cumplimiento y pago), VENCIMIENTOS (plazos F.931/F30), QR (tu pase de acceso)."
    };

    public static string NotLinkedText(string locale) => locale switch
    {
        "pt" => "Este número não está vinculado a uma empresa contratada. Peça ao administrador para vinculá-lo.",
        "en" => "This number is not linked to a contractor. Ask your host administrator to link it.",
        _ => "Este número no está vinculado a una contratista. Pedile al administrador que lo vincule."
    };

    public static string MediaReceivedText(string locale, string portalUrl) => locale switch
    {
        "pt" => $"Documento recebido. Para enviá-lo à verificação, carregue-o no portal: {portalUrl}",
        "en" => $"Document received. Please upload it in the portal for verification: {portalUrl}",
        _ => $"Documento recibido. Para enviarlo a verificación, cargalo en el portal: {portalUrl}"
    };

    public static string QrText(string locale, string portalUrl) => locale switch
    {
        "pt" => $"Seu GatePass assinado está disponível no portal: {portalUrl}",
        "en" => $"Your signed GatePass is available in the portal: {portalUrl}",
        _ => $"Tu GatePass firmado está disponible en el portal: {portalUrl}"
    };

    public static string StatusText(string locale, PaymentClearanceDecision d)
    {
        var head = locale switch
        {
            "pt" => $"{d.ContractorName} ({d.BillingPeriod}): {(d.IsPaymentCleared ? "LIBERADO para pagamento" : "PAGAMENTO RETIDO")}.",
            "en" => $"{d.ContractorName} ({d.BillingPeriod}): {(d.IsPaymentCleared ? "CLEARED for payment" : "PAYMENT ON HOLD")}.",
            _ => $"{d.ContractorName} ({d.BillingPeriod}): {(d.IsPaymentCleared ? "HABILITADO para pago" : "PAGO RETENIDO")}."
        };
        return d.IsPaymentCleared || d.BlockingReasons.Count == 0
            ? head
            : head + " " + string.Join("; ", d.BlockingReasons.Take(3));
    }

    public static string DueText(string locale, PaymentClearanceDecision d)
    {
        var pending = d.Rules.Where(r => !r.Satisfied).Select(r => r.DisplayName).Take(5).ToList();
        if (pending.Count == 0)
        {
            return locale switch
            {
                "pt" => $"Sem pendências em {d.BillingPeriod}.",
                "en" => $"Nothing pending for {d.BillingPeriod}.",
                _ => $"Sin pendientes en {d.BillingPeriod}."
            };
        }

        var label = locale switch { "pt" => "Pendente", "en" => "Pending", _ => "Pendiente" };
        return string.Create(CultureInfo.InvariantCulture, $"{label} {d.BillingPeriod}: {string.Join(", ", pending)}.");
    }

    public static string RateLimitedText(string locale) => locale switch
    {
        "pt" => "Muitos arquivos em pouco tempo. Tente novamente em uma hora.",
        "en" => "Too many files in a short time. Please try again in an hour.",
        _ => "Demasiados archivos en poco tiempo. Probá de nuevo en una hora."
    };

    public static string MediaRejectedText(string locale, string code)
    {
        var reason = code switch
        {
            "too-large" => locale switch { "pt" => "o arquivo é muito grande (máx. 10 MB)", "en" => "the file is too large (max 10 MB)", _ => "el archivo es muy grande (máx. 10 MB)" },
            "unsupported-type" => locale switch { "pt" => "formato não suportado (use PDF, JPG, PNG ou WebP)", "en" => "unsupported format (use PDF, JPG, PNG or WebP)", _ => "formato no soportado (usá PDF, JPG, PNG o WebP)" },
            "malware" => locale switch { "pt" => "o arquivo foi bloqueado por segurança", "en" => "the file was blocked for security reasons", _ => "el archivo fue bloqueado por seguridad" },
            _ => locale switch { "pt" => "não foi possível baixar o arquivo; reenvie", "en" => "the file could not be downloaded; please resend", _ => "no pudimos descargar el archivo; reenvialo" }
        };
        return locale switch
        {
            "pt" => $"Arquivo não aceito: {reason}.",
            "en" => $"File not accepted: {reason}.",
            _ => $"Archivo no aceptado: {reason}."
        };
    }

    private static bool ContainsAny(string text, params string[] needles) =>
        needles.Any(n => text.Contains(n, StringComparison.Ordinal));
}
