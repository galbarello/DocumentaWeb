namespace Documenta.Web.Localization;

public static class LocaleResolver
{
    public const string CookieName = "documenta.lang";
    private static readonly AsyncLocal<AppLocale?> AmbientLocale = new();

    /// <summary>Ambient request locale for API error localization within the current async flow.</summary>
    public static AppLocale Current
    {
        get => AmbientLocale.Value ?? AppLocale.En;
        set => AmbientLocale.Value = value;
    }

    /// <summary>Cookie (explicit user choice) wins over <c>Accept-Language</c>; defaults to English.</summary>
    public static AppLocale Resolve(HttpContext? http)
    {
        if (http is null)
        {
            return AppLocale.En;
        }

        if (http.Request.Cookies.TryGetValue(CookieName, out var cookie) && AppLocale.Match(cookie) is { } chosen)
        {
            return chosen;
        }

        return AppLocale.FromAcceptLanguage(http.Request.Headers.AcceptLanguage.ToString());
    }
}

/// <summary>
/// Resolves localized <c>error.&lt;code&gt;</c> messages for API <c>DomainError</c> responses
/// using <see cref="LocaleResolver.Current"/> (populated from <c>documenta.lang</c> or <c>Accept-Language</c>).
/// </summary>
public static class DomainErrorLocalizer
{
    public static string Localize(string? errorCode, string fallbackMessage, AppLocale? locale = null)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
        {
            return fallbackMessage;
        }

        var target = locale ?? LocaleResolver.Current;
        var key = $"error.{errorCode.Trim()}";
        return LocaleCatalog.Default.TryGet(target, key, out var localized) ? localized : fallbackMessage;
    }
}

internal static class LocalizationEndpoints
{
    public static void MapLocalizationEndpoints(this WebApplication app) =>
        app.MapGet("/set-language", (string? lang, string? returnUrl, HttpContext http) =>
        {
            if (AppLocale.Match(lang) is { } locale)
            {
                http.Response.Cookies.Append(LocaleResolver.CookieName, locale.Code, new CookieOptions
                {
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                    HttpOnly = true,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = http.Request.IsHttps,
                    Path = "/"
                });
            }

            return Results.LocalRedirect(WebAuthAndEvidenceEndpoints.SanitizeReturnUrl(returnUrl));
        }).AllowAnonymous();
}
