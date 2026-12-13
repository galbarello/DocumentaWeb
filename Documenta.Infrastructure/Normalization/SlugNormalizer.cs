namespace Documenta.Infrastructure.Normalization;

/// <summary>
/// Canonical identifier normalization for tenant, contractor organization, and site slugs.
/// </summary>
public static class SlugNormalizer
{
    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Trim().ToLowerInvariant();
    }

    public static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}
