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

    internal sealed record WhatsAppLinkRequest(string Phone, string? Locale, string? WorkerId = null);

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

            var existing = await directory.FindActiveAsync(req.Phone, ct).ConfigureAwait(false);
            if (existing is not null
                && (existing.TenantId != tenantId || existing.ContractorOrgId != contractorOrgId))
            {
                return Results.Conflict(new { error = "This phone is already linked to another contractor. Revoke that link first." });
            }

            var link = await directory.LinkAsync(req.Phone, tenantId, contractorOrgId, req.Locale, req.WorkerId, ct).ConfigureAwait(false);
            return Results.Ok(link);
        })).RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapDelete("/tenants/{tenantId}/contractors/{contractorOrgId}/whatsapp-link/{phone}", (
            string tenantId,
            string contractorOrgId,
            string phone,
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

            return await directory.RevokeAsync(phone, tenantId, contractorOrgId, ct).ConfigureAwait(false)
                ? Results.NoContent()
                : Results.NotFound();
        })).RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapEmergencyWaiverEndpoints(auth);
        apiV1.MapPrivacyPolicyEndpoints(auth);
        apiV1.MapEntitlementEndpoints(auth);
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
            WhatsAppIngestQueue queue,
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

            // Enqueue only; Meta expects a fast 200. A full queue returns 503 so Meta retries later.
            foreach (var message in ParseMessages(body))
            {
                if (!queue.TryEnqueue(message))
                {
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
            }

            return Results.Ok();
        }).AllowAnonymous().DisableAntiforgery();
    }

    internal static List<InboundWhatsAppMessage> ParseMessages(byte[] body)
    {
        var result = new List<InboundWhatsAppMessage>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("entry", out var entries))
            {
                return result;
            }

            foreach (var m in entries.EnumerateArray()
                .Where(e => e.TryGetProperty("changes", out _))
                .SelectMany(e => e.GetProperty("changes").EnumerateArray())
                .Where(c => c.TryGetProperty("value", out var v) && v.TryGetProperty("messages", out _))
                .SelectMany(c => c.GetProperty("value").GetProperty("messages").EnumerateArray()))
            {
                var parsed = ParseOne(m);
                if (parsed is not null)
                {
                    result.Add(parsed);
                }
            }
        }
        catch (JsonException)
        {
            // Malformed payload from an authenticated sender: ignore silently.
        }

        return result;
    }

    private static InboundWhatsAppMessage? ParseOne(JsonElement m)
    {
        var from = Str(m, "from");
        if (string.IsNullOrWhiteSpace(from))
        {
            return null;
        }

        var type = Str(m, "type") ?? "text";
        var id = Str(m, "id") ?? Guid.NewGuid().ToString("N");
        var text = m.TryGetProperty("text", out var tx) ? Str(tx, "body") : null;
        if (type == "interactive" && m.TryGetProperty("interactive", out var interactive))
        {
            if (interactive.TryGetProperty("button_reply", out var btn))
            {
                text = Str(btn, "id") ?? Str(btn, "title");
            }
            else if (interactive.TryGetProperty("list_reply", out var lst))
            {
                text = Str(lst, "id") ?? Str(lst, "title");
            }
        }
        string? mediaId = null, mime = null, fileName = null, caption = null;
        if (type is "image" or "document" && m.TryGetProperty(type, out var media))
        {
            mediaId = Str(media, "id");
            mime = Str(media, "mime_type");
            fileName = Str(media, "filename");
            caption = Str(media, "caption");
        }

        return new InboundWhatsAppMessage(id, from, type, text, mediaId, mime, fileName, caption);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
