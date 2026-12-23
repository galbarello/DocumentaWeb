using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Web;

/// <summary>
/// Conditional HTTP <c>ETag</c> (<c>304 Not Modified</c>) helper backed by <see cref="IProjectionEpochStore"/> (<c>ADR-0033</c>).
/// Runs after <c>TenantAuthorizationGuard</c> and before projection queries so unchanged polls avoid MongoDB reads.
/// </summary>
internal static class ProjectionETagHelper
{
    public static async Task<IResult> ExecuteWithETagAsync<T>(
        HttpContext http,
        string tenantId,
        string? scopeKey,
        Func<Task<T>> loadPayload,
        CancellationToken ct = default)
    {
        var epochStore = http.RequestServices.GetService<IProjectionEpochStore>();
        if (epochStore is null)
        {
            return Results.Ok(await loadPayload().ConfigureAwait(false));
        }

        var normTenant = SlugNormalizer.Normalize(tenantId);
        var epoch = await epochStore.GetEpochAsync(normTenant, ct).ConfigureAwait(false);
        var etag = BuildETag(normTenant, epoch, scopeKey);

        http.Response.Headers.CacheControl = "private, no-cache";
        http.Response.Headers.ETag = etag;

        var ifNoneMatch = http.Request.Headers.IfNoneMatch.ToString();
        if (!string.IsNullOrWhiteSpace(ifNoneMatch) && MatchesETag(ifNoneMatch, etag))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        var payload = await loadPayload().ConfigureAwait(false);
        return Results.Ok(payload);
    }

    internal static string BuildETag(string normTenant, long epoch, string? scopeKey)
    {
        if (string.IsNullOrWhiteSpace(scopeKey))
        {
            return $"W/\"{normTenant}-{epoch}\"";
        }

        var scopeHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scopeKey)))[..8];
        return $"W/\"{normTenant}-{epoch}-{scopeHash}\"";
    }

    internal static bool MatchesETag(string headerValue, string currentETag)
    {
        foreach (var raw in headerValue.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim();
            if (token == "*" || string.Equals(token, currentETag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
