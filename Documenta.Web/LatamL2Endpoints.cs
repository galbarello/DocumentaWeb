using System.Text.Json;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Localization;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

/// <summary>
/// HTTP adapter for a government registry gateway (ARCA/AFIP constancia, SII, DT F30 verification).
/// Expects GET {endpoint}?taxId=... returning { "found": bool, "status": "...", "legalName": "..." }.
/// Degrades to the offline checksum validator on any upstream failure (never blocks onboarding).
/// </summary>
public sealed class HttpRegistryValidator(
    string countryCode,
    string endpoint,
    string? apiKey,
    HttpClient http) : IGovernmentRegistryValidator
{
    private readonly OfflineRegistryValidator _offline = new(countryCode);

    public string CountryCode { get; } = countryCode.Trim().ToUpperInvariant();

    public async Task<RegistryLookupResult> LookupTaxStatusAsync(string taxId, CancellationToken ct = default)
    {
        var local = await _offline.LookupTaxStatusAsync(taxId, ct).ConfigureAwait(false);
        if (!local.Found)
        {
            return local;
        }

        try
        {
            var url = $"{endpoint}{(endpoint.Contains('?', StringComparison.Ordinal) ? '&' : '?')}taxId={Uri.EscapeDataString(local.TaxId)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                req.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);
            }

            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var found = root.TryGetProperty("found", out var f) && f.ValueKind == JsonValueKind.True;
            var status = root.TryGetProperty("status", out var s) ? s.GetString() ?? "UNKNOWN" : "UNKNOWN";
            var name = root.TryGetProperty("legalName", out var n) ? n.GetString() : null;
            return local with { Found = found, Status = status, LegalName = name, Source = "registry-http" };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return local with { Detail = $"registry-unavailable: {ex.GetType().Name}; fell back to offline checksum." };
        }
    }
}

internal static class LatamL2Endpoints
{
    internal sealed record RegistryLookupRequest(string CountryCode, string TaxId);

    internal sealed record VerifyClauseRequest(string CountryCode, string Text, string? HostTaxId, string? ExpectedPeriod, string? RuleCode);

    internal sealed record WhatsAppLinkRequest(string Phone, string? Locale);

    private const int MaxClauseTextChars = 200_000;

    public static void MapLatamL2ApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };

        apiV1.MapPost("/latam/registry/lookup", async (RegistryLookupRequest req, GovernmentRegistryService registry, CancellationToken ct) =>
            Results.Ok(await registry.LookupAsync(req.CountryCode, req.TaxId, ct).ConfigureAwait(false)))
            .RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapPost("/latam/verify-clause", (VerifyClauseRequest req) =>
        {
            if (string.IsNullOrWhiteSpace(req.Text) || req.Text.Length > MaxClauseTextChars)
            {
                return Results.BadRequest(new { error = $"text is required and must be <= {MaxClauseTextChars} characters." });
            }

            return Results.Ok(StatutoryClauseAnalyzer.Analyze(req.CountryCode, req.Text, req.HostTaxId, req.ExpectedPeriod, req.RuleCode));
        }).RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapPost("/tenants/{tenantId}/contractors/{contractorOrgId}/whatsapp-link", (
            string tenantId,
            string contractorOrgId,
            WhatsAppLinkRequest req,
            HttpContext http,
            WhatsAppContactDirectory directory,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            if (!GatePassEndpoints.IsHostWideReader(actor, tenantId))
            {
                GatePassEndpoints.EnsureContractorOwnsResource(actor, contractorOrgId);
            }

            if (WhatsAppContactDirectory.NormalizePhone(req.Phone).Length < 8)
            {
                return Results.BadRequest(new { error = "A valid international phone number is required." });
            }

            var link = await directory.LinkAsync(req.Phone, tenantId, contractorOrgId, req.Locale, ct).ConfigureAwait(false);
            return Results.Ok(link);
        })).RequireAuthorization(auth).DisableAntiforgery();
    }

    public static void MapWhatsAppWebhook(this WebApplication app)
    {
        app.MapGet("/webhooks/whatsapp", (HttpContext http, IConfiguration cfg) =>
        {
            var q = http.Request.Query;
            var token = cfg["WhatsApp:VerifyToken"];
            return !string.IsNullOrEmpty(token) && q["hub.mode"] == "subscribe" && q["hub.verify_token"] == token
                ? Results.Text(q["hub.challenge"].ToString())
                : Results.StatusCode(StatusCodes.Status403Forbidden);
        }).AllowAnonymous();

        app.MapPost("/webhooks/whatsapp", async (
            HttpContext http,
            IConfiguration cfg,
            WhatsAppContactDirectory directory,
            PaymentClearanceEvaluator evaluator,
            IWhatsAppSender sender,
            CancellationToken ct) =>
        {
            var secret = cfg["WhatsApp:AppSecret"];
            if (string.IsNullOrWhiteSpace(secret))
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            using var ms = new MemoryStream();
            await http.Request.Body.CopyToAsync(ms, ct).ConfigureAwait(false);
            var body = ms.ToArray();
            if (!WhatsAppConcierge.VerifySignature(secret, body, http.Request.Headers["X-Hub-Signature-256"].ToString()))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            var portalUrl = cfg["WhatsApp:PortalUrl"] ?? "https://app.documenta.example/contractor";
            foreach (var (from, type, text) in ParseMessages(body))
            {
                var reply = await BuildReplyAsync(from, type, text, directory, evaluator, portalUrl, ct).ConfigureAwait(false);
                await sender.SendTextAsync(from, reply, ct).ConfigureAwait(false);
            }

            return Results.Ok();
        }).AllowAnonymous().DisableAntiforgery();
    }

    internal static async Task<string> BuildReplyAsync(
        string from,
        string type,
        string? text,
        WhatsAppContactDirectory directory,
        PaymentClearanceEvaluator evaluator,
        string portalUrl,
        CancellationToken ct)
    {
        var link = await directory.FindAsync(from, ct).ConfigureAwait(false);
        if (link is null)
        {
            return WhatsAppConcierge.NotLinkedText("es");
        }

        if (type is "image" or "document")
        {
            return WhatsAppConcierge.MediaReceivedText(link.Locale, portalUrl);
        }

        switch (WhatsAppConcierge.Route(text))
        {
            case WhatsAppIntent.Qr:
                return WhatsAppConcierge.QrText(link.Locale, portalUrl);
            case WhatsAppIntent.Status:
                return WhatsAppConcierge.StatusText(link.Locale,
                    await evaluator.EvaluateAsync(link.TenantId, link.ContractorOrgId, ct: ct).ConfigureAwait(false));
            case WhatsAppIntent.DueDates:
                return WhatsAppConcierge.DueText(link.Locale,
                    await evaluator.EvaluateAsync(link.TenantId, link.ContractorOrgId, ct: ct).ConfigureAwait(false));
            default:
                return WhatsAppConcierge.HelpText(link.Locale);
        }
    }

    internal static List<(string From, string Type, string? Text)> ParseMessages(byte[] body)
    {
        var result = new List<(string, string, string?)>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("entry", out var entries))
            {
                return result;
            }

            foreach (var entry in entries.EnumerateArray())
            {
                if (!entry.TryGetProperty("changes", out var changes))
                {
                    continue;
                }

                foreach (var change in changes.EnumerateArray())
                {
                    if (!change.TryGetProperty("value", out var value) || !value.TryGetProperty("messages", out var msgs))
                    {
                        continue;
                    }

                    foreach (var m in msgs.EnumerateArray())
                    {
                        var from = m.TryGetProperty("from", out var f) ? f.GetString() : null;
                        var type = m.TryGetProperty("type", out var t) ? t.GetString() ?? "text" : "text";
                        string? text = m.TryGetProperty("text", out var tx) && tx.TryGetProperty("body", out var b) ? b.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(from))
                        {
                            result.Add((from, type, text));
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Malformed payload from an authenticated sender: ignore silently.
        }

        return result;
    }
}
