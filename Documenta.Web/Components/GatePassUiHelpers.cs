using System.Globalization;
using Documenta.Domain.GatePass;

namespace Documenta.Web.Components;

/// <summary>
/// Centralized GatePass UI badge class, status label, and timestamp formatting helpers.
/// </summary>
public static class GatePassUiHelpers
{
    public static string GetCredentialBadgeClass(CredentialStatus status) => status switch
    {
        CredentialStatus.Approved => "badge-published",
        CredentialStatus.Submitted => "badge-inreview",
        CredentialStatus.Rejected => "badge-overdue",
        CredentialStatus.Revoked => "badge-overdue",
        _ => "badge-draft"
    };

    public static string GetCredentialStatusTextBadgeClass(string statusText) => statusText switch
    {
        "Approved" => "badge-published",
        "Submitted" => "badge-inreview",
        "Rejected" or "Revoked" or "Missing" => "badge-overdue",
        _ => "badge-archived"
    };

    public static string FormatClearance(ClearanceStatus status) => status switch
    {
        ClearanceStatus.Cleared => "Cleared",
        ClearanceStatus.ExpiringSoon => "Expiring Soon",
        _ => "Denied"
    };

    public static string GetClearanceBadgeClass(ClearanceStatus status) => status switch
    {
        ClearanceStatus.Cleared => "badge-published",
        ClearanceStatus.ExpiringSoon => "badge-draft",
        _ => "badge-overdue"
    };

    public static string ShortHash(string? hashHex, int prefixLength = 16) =>
        string.IsNullOrWhiteSpace(hashHex)
            ? "—"
            : hashHex.Length > prefixLength ? $"{hashHex[..prefixLength]}…" : hashHex;

    public static string FormatUtcDateTime(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    public static string FormatUtcDate(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string FormatExpiryCountdown(
        ComplianceCredentialView? credential,
        ComplianceRuleDefinition rule,
        DateTimeOffset now)
    {
        if (credential is null)
        {
            return "Not submitted";
        }

        if (credential.ExpiresAtUtc is not { } expires)
        {
            return rule.RequiresExpiryDate ? "Expiry date missing" : "Valid (no expiry)";
        }

        if (expires <= now)
        {
            var expiredDays = Math.Max(0, (int)Math.Round((now - expires).TotalDays, MidpointRounding.AwayFromZero));
            return string.Create(CultureInfo.InvariantCulture, $"Expired {expiredDays}d ago");
        }

        var daysRemaining = Math.Max(0, (int)Math.Round((expires - now).TotalDays, MidpointRounding.AwayFromZero));
        return string.Create(CultureInfo.InvariantCulture, $"Expires in {daysRemaining}d");
    }
}
