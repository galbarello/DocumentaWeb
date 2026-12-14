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

public sealed record WhatsAppContactLink(string Phone, string TenantId, string ContractorOrgId, string Locale);

/// <summary>Persistence seam for phone to contractor links.</summary>
public interface IWhatsAppContactStore
{
    Task SaveAsync(WhatsAppContactLink link, CancellationToken ct = default);

    Task<WhatsAppContactLink?> FindAsync(string normalizedPhone, CancellationToken ct = default);
}

public sealed class InMemoryWhatsAppContactStore : IWhatsAppContactStore
{
    private readonly ConcurrentDictionary<string, WhatsAppContactLink> _links = new(StringComparer.Ordinal);

    public Task SaveAsync(WhatsAppContactLink link, CancellationToken ct = default)
    {
        _links[link.Phone] = link;
        return Task.CompletedTask;
    }

    public Task<WhatsAppContactLink?> FindAsync(string normalizedPhone, CancellationToken ct = default) =>
        Task.FromResult(_links.TryGetValue(normalizedPhone, out var l) ? l : null);
}

public sealed class MongoWhatsAppContactStore(IMongoDatabase database) : IWhatsAppContactStore
{
    private readonly IMongoCollection<ContactDoc> _collection = database.GetCollection<ContactDoc>("gp_whatsapp_contacts");

    [BsonIgnoreExtraElements]
    private sealed class ContactDoc
    {
        [BsonId]
        public string Phone { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string Locale { get; set; } = "es";
    }

    public Task SaveAsync(WhatsAppContactLink link, CancellationToken ct = default) =>
        _collection.ReplaceOneAsync(
            d => d.Phone == link.Phone,
            new ContactDoc { Phone = link.Phone, TenantId = link.TenantId, ContractorOrgId = link.ContractorOrgId, Locale = link.Locale },
            new ReplaceOptions { IsUpsert = true },
            ct);

    public async Task<WhatsAppContactLink?> FindAsync(string normalizedPhone, CancellationToken ct = default)
    {
        var doc = await _collection.Find(d => d.Phone == normalizedPhone).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null ? null : new WhatsAppContactLink(doc.Phone, doc.TenantId, doc.ContractorOrgId, doc.Locale);
    }
}

/// <summary>Phone to contractor directory backed by <see cref="IWhatsAppContactStore"/> (Mongo in production).</summary>
public sealed class WhatsAppContactDirectory(IWhatsAppContactStore store)
{
    public static string NormalizePhone(string? phone) =>
        new((phone ?? string.Empty).Where(char.IsDigit).ToArray());

    public async Task<WhatsAppContactLink> LinkAsync(string phone, string tenantId, string contractorOrgId, string? locale, CancellationToken ct = default)
    {
        var link = new WhatsAppContactLink(NormalizePhone(phone), tenantId, contractorOrgId, NormalizeLocale(locale));
        await store.SaveAsync(link, ct).ConfigureAwait(false);
        return link;
    }

    public Task<WhatsAppContactLink?> FindAsync(string phone, CancellationToken ct = default) =>
        store.FindAsync(NormalizePhone(phone), ct);

    public static string NormalizeLocale(string? locale)
    {
        var l = (locale ?? "es").Trim().ToLowerInvariant();
        return l.StartsWith("pt", StringComparison.Ordinal) ? "pt" : l.StartsWith("en", StringComparison.Ordinal) ? "en" : "es";
    }
}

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

    private static bool ContainsAny(string text, params string[] needles) =>
        needles.Any(n => text.Contains(n, StringComparison.Ordinal));
}
