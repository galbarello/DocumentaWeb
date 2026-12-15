using System.Reflection;
using System.Text.Json;

namespace Documenta.Web.Localization;

/// <summary>
/// Immutable per-locale string catalog loaded from the embedded <c>locales/*.json</c> files.
/// <c>en.json</c> is the source of truth (entries may carry metadata); other locales are flat key → text maps,
/// and regional variants (<c>es-AR</c>, <c>es-CL</c>) only contain deltas over their parent.
/// </summary>
public sealed class LocaleCatalog
{
    private static readonly Lazy<LocaleCatalog> DefaultCatalog = new(() => LoadFromAssembly(typeof(LocaleCatalog).Assembly));

    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> _byLocale;

    public LocaleCatalog(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> byLocale)
    {
        _byLocale = byLocale;
    }

    public static LocaleCatalog Default => DefaultCatalog.Value;

    public static LocaleCatalog LoadFromAssembly(Assembly assembly)
    {
        var byLocale = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var locale in AppLocale.All)
        {
            using var stream = assembly.GetManifestResourceStream($"locales/{locale.Code}.json");
            byLocale[locale.Code] = stream is null ? new Dictionary<string, string>() : Parse(stream);
        }

        return new LocaleCatalog(byLocale);
    }

    /// <summary>Walks the locale's fallback chain and returns the first translation found.</summary>
    public bool TryGet(AppLocale locale, string key, out string text)
    {
        foreach (var code in locale.Chain)
        {
            if (_byLocale.TryGetValue(code, out var map) && map.TryGetValue(key, out var found))
            {
                text = found;
                return true;
            }
        }

        text = string.Empty;
        return false;
    }

    public IReadOnlyCollection<string> Keys(string localeCode) =>
        _byLocale.TryGetValue(localeCode, out var map) ? map.Keys.ToArray() : [];

    private static Dictionary<string, string> Parse(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            var text = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Object when property.Value.TryGetProperty("text", out var t) => t.GetString(),
                _ => null
            };

            if (!string.IsNullOrEmpty(text))
            {
                result[property.Name] = text;
            }
        }

        return result;
    }
}
