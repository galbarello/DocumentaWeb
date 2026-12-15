namespace Documenta.Web.Localization;

public static class LocaleResolver
{
    public const string CookieName = "documenta.lang";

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
