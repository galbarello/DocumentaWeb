using System.Globalization;
using System.Net;
using Documenta.Web;
using Documenta.Web.Localization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class LocalizationFoundationTests
{
    private static LocaleCatalog Catalog(
        Dictionary<string, string>? en = null,
        Dictionary<string, string>? es = null,
        Dictionary<string, string>? esAr = null) =>
        new(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en"] = en ?? [],
            ["es"] = es ?? [],
            ["es-AR"] = esAr ?? [],
            ["es-CL"] = new Dictionary<string, string>(),
            ["pt-BR"] = new Dictionary<string, string>()
        });

    private static IReadOnlyDictionary<string, object?> Args(string name, object? value) =>
        new Dictionary<string, object?> { [name] = value };

    // ---- catalog & fallback chains -------------------------------------------------------------

    [Test]
    public void FallbackChain_WalksRegionalToNeutralToEnglishAndFinallyReturnsKey()
    {
        var catalog = Catalog(
            en: new() { ["a"] = "en-a", ["b"] = "en-b", ["c"] = "en-c" },
            es: new() { ["a"] = "es-a", ["b"] = "es-b" },
            esAr: new() { ["a"] = "ar-a" });
        var loc = new UiLocalizer(catalog);
        loc.SetLanguage("es-AR");

        Assert.That(loc.T("a"), Is.EqualTo("ar-a"), "regional delta wins");
        Assert.That(loc.T("b"), Is.EqualTo("es-b"), "falls back to neutral es");
        Assert.That(loc.T("c"), Is.EqualTo("en-c"), "falls back to en");
        Assert.That(loc.T("missing"), Is.EqualTo("missing"), "unknown key is visible, never blank");

        loc.SetLanguage("es-CL");
        Assert.That(loc.T("a"), Is.EqualTo("es-a"), "es-CL has no es-AR leakage");
    }

    [Test]
    public void ShippedCatalog_LoadsAllLocalesAndSpanishPortugueseAreComplete()
    {
        var catalog = LocaleCatalog.Default;
        var enKeys = catalog.Keys("en");

        Assert.That(enKeys, Has.Count.GreaterThanOrEqualTo(35));
        Assert.That(catalog.Keys("es"), Is.SupersetOf(enKeys));
        Assert.That(catalog.Keys("pt-BR"), Is.SupersetOf(enKeys));
        Assert.That(catalog.Keys("es-AR"), Is.SubsetOf(enKeys));
        Assert.That(catalog.Keys("es-CL"), Is.SubsetOf(enKeys));

        var loc = new UiLocalizer();
        loc.SetLanguage("es-AR");
        Assert.That(loc.T("auth.switch"), Is.EqualTo("Cambiá"), "rioplatense voseo delta");
        Assert.That(loc.T("nav.hub"), Is.EqualTo("Panel GatePass"));
        loc.SetLanguage("es-CL");
        Assert.That(loc.T("auth.switch"), Is.EqualTo("Cambiar"));
    }

    // ---- ICU subset ---------------------------------------------------------------------------

    [TestCase("en", 1, "1 person on site")]
    [TestCase("en", 0, "No one on site")]
    [TestCase("en", 1234, "1,234 people on site")]
    [TestCase("es", 1, "1 persona en planta")]
    [TestCase("es-AR", 1234, "1.234 personas en planta")]
    [TestCase("pt-BR", 0, "0 pessoa na planta")]
    [TestCase("pt-BR", 2, "2 pessoas na planta")]
    public void Plurals_FollowLocaleRules(string language, int count, string expected)
    {
        var catalog = Catalog(
            en: new() { ["muster"] = "{count, plural, =0 {No one on site} one {# person on site} other {# people on site}}" },
            es: new() { ["muster"] = "{count, plural, one {# persona en planta} other {# personas en planta}}" });
        var ptCatalog = new LocaleCatalog(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en"] = new Dictionary<string, string>(),
            ["pt-BR"] = new Dictionary<string, string>
            {
                ["muster"] = "{count, plural, one {# pessoa na planta} other {# pessoas na planta}}"
            }
        });

        var loc = new UiLocalizer(language == "pt-BR" ? ptCatalog : catalog);
        loc.SetLanguage(language);

        Assert.That(loc.T("muster", Args("count", count)), Is.EqualTo(expected));
    }

    [Test]
    public void Placeholders_FormatNumbersAndDatesPerLocaleAndKeepUnknownArgsVisible()
    {
        var catalog = Catalog(en: new() { ["msg"] = "Expires {date}, {n} items, {missing}" });
        var loc = new UiLocalizer(catalog);
        var args = new Dictionary<string, object?> { ["date"] = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), ["n"] = 1500 };

        Assert.That(loc.T("msg", args), Is.EqualTo("Expires 12/31/2026, 1,500 items, {missing}"));
        loc.SetLanguage("es-CL");
        Assert.That(loc.T("msg", args), Is.EqualTo("Expires 31-12-2026, 1.500 items, {missing}"));
    }

    // ---- locale matching & resolution ---------------------------------------------------------

    [TestCase("es-AR", "es-AR")]
    [TestCase("es_ar", "es-AR")]
    [TestCase("ES-CL", "es-CL")]
    [TestCase("es-MX", "es")]
    [TestCase("es-ES", "es")]
    [TestCase("pt-PT", "pt-BR")]
    [TestCase("pt", "pt-BR")]
    [TestCase("en-GB", "en")]
    [TestCase("fr-FR", "en")]
    [TestCase("est", "en")]
    [TestCase("", "en")]
    [TestCase(null, "en")]
    public void Normalize_MapsTagsToSupportedLocales(string? raw, string expected) =>
        Assert.That(AppLocale.Normalize(raw).Code, Is.EqualTo(expected));

    [TestCase("es-CL,es;q=0.9,en;q=0.8", "es-CL")]
    [TestCase("en;q=0.5,es-AR;q=0.9", "es-AR")]
    [TestCase("fr-FR,fr;q=0.9,pt;q=0.8", "pt-BR")]
    [TestCase("de,fr", "en")]
    [TestCase("es;q=0,pt-BR;q=0.2", "pt-BR")]
    [TestCase("*", "en")]
    [TestCase(null, "en")]
    public void AcceptLanguage_PicksBestSupportedLocaleHonouringQ(string? header, string expected) =>
        Assert.That(AppLocale.FromAcceptLanguage(header).Code, Is.EqualTo(expected));

    [Test]
    public void Resolver_CookieBeatsAcceptLanguageAndDefaultsToEnglish()
    {
        var http = new DefaultHttpContext();
        Assert.That(LocaleResolver.Resolve(http).Code, Is.EqualTo("en"));
        Assert.That(LocaleResolver.Resolve(null).Code, Is.EqualTo("en"));

        http.Request.Headers.AcceptLanguage = "pt-BR,pt;q=0.9";
        Assert.That(LocaleResolver.Resolve(http).Code, Is.EqualTo("pt-BR"));

        http.Request.Headers.Cookie = $"{LocaleResolver.CookieName}=es-CL";
        Assert.That(LocaleResolver.Resolve(http).Code, Is.EqualTo("es-CL"));

        http.Request.Headers.Cookie = $"{LocaleResolver.CookieName}=klingon";
        Assert.That(LocaleResolver.Resolve(http).Code, Is.EqualTo("pt-BR"), "invalid cookie is ignored");
    }

    // ---- ICU-independent formatting -----------------------------------------------------------

    [Test]
    public void Formats_AreExplicitPerLocaleRegardlessOfGlobalizationMode()
    {
        var date = new DateTimeOffset(2026, 3, 9, 14, 5, 0, TimeSpan.Zero);

        Assert.That(AppLocale.En.FormatDate(date), Is.EqualTo("03/09/2026"));
        Assert.That(AppLocale.EsAr.FormatDate(date), Is.EqualTo("09/03/2026"));
        Assert.That(AppLocale.EsCl.FormatDate(date), Is.EqualTo("09-03-2026"));
        Assert.That(AppLocale.PtBr.FormatDateTime(date), Is.EqualTo("09/03/2026 14:05"));

        Assert.That(AppLocale.En.FormatNumber(1234567.5m), Is.EqualTo("1,234,567.5"));
        Assert.That(AppLocale.EsAr.FormatNumber(1234567.5m), Is.EqualTo("1.234.567,5"));
        Assert.That(AppLocale.PtBr.FormatNumber(-42m), Is.EqualTo("-42"));

        Assert.That(AppLocale.En.FormatCurrency(1234.5m, "USD"), Is.EqualTo("$1,234.50"));
        Assert.That(AppLocale.EsAr.FormatCurrency(1234.5m, "ARS"), Is.EqualTo("$ 1.234,50"));
        Assert.That(AppLocale.EsCl.FormatCurrency(1234.4m, "CLP"), Is.EqualTo("$1.234"));
        Assert.That(AppLocale.PtBr.FormatCurrency(1234.5m, "BRL"), Is.EqualTo("R$ 1.234,50"));
        Assert.That(AppLocale.EsAr.FormatCurrency(10m, "USD"), Is.EqualTo("US$ 10,00"));
        Assert.That(AppLocale.En.FormatCurrency(10m, "MXN"), Is.EqualTo("MXN 10.00"));

        var loc = new UiLocalizer();
        loc.SetLanguage("pt-BR");
        Assert.That(loc.FormatCurrency(99.9m, "brl"), Is.EqualTo("R$ 99,90"));
        Assert.That(loc.FormatNumber(1000m), Is.EqualTo("1.000"));
        Assert.That(loc.FormatDate(date), Is.EqualTo("09/03/2026"));
        Assert.That(CultureInfo.InvariantCulture.Name, Is.Empty);
    }

    // ---- /set-language endpoint ---------------------------------------------------------------

    [TestCase("es-AR", "/gatepass", "/gatepass", true)]
    [TestCase("pt", "https://evil.example/x", "/", true)]
    [TestCase("es-CL", "//evil.example", "/", true)]
    [TestCase("klingon", "/ok", "/ok", false)]
    public async Task SetLanguageEndpoint_SetsCookieAndOnlyRedirectsLocally(
        string lang, string returnUrl, string expectedLocation, bool expectCookie)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapLocalizationEndpoints();
        await app.StartAsync();

        var address = app.Urls.First();
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var client = new HttpClient(handler) { BaseAddress = new Uri(address) };

        using var response = await client.GetAsync(
            $"/set-language?lang={Uri.EscapeDataString(lang)}&returnUrl={Uri.EscapeDataString(returnUrl)}");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo(expectedLocation));

        var hasCookie = response.Headers.TryGetValues("Set-Cookie", out var cookies)
            && cookies.Any(c => c.StartsWith(LocaleResolver.CookieName + "=", StringComparison.Ordinal));
        Assert.That(hasCookie, Is.EqualTo(expectCookie));
        if (expectCookie)
        {
            var cookie = cookies!.First(c => c.StartsWith(LocaleResolver.CookieName, StringComparison.Ordinal));
            Assert.That(cookie, Does.Contain("httponly").IgnoreCase.And.Contain("samesite=lax").IgnoreCase);
        }

        await app.StopAsync();
    }

    [Test]
    public void DomainErrorLocalizer_ResolvesPerLocale_AndFallsBackForUnknownCodes()
    {
        Assert.That(
            DomainErrorLocalizer.Localize("four-eyes-violation", "fallback", AppLocale.EsAr),
            Does.Contain("cuatro-ojos"));
        Assert.That(
            DomainErrorLocalizer.Localize("four-eyes-violation", "fallback", AppLocale.PtBr),
            Does.Contain("4-olhos"));
        Assert.That(
            DomainErrorLocalizer.Localize("unknown-custom-code", "Raw domain fallback", AppLocale.Es),
            Is.EqualTo("Raw domain fallback"));

        LocaleResolver.Current = AppLocale.PtBr;
        try
        {
            Assert.That(
                DomainErrorLocalizer.Localize("tenant-forbidden", "fallback"),
                Does.Contain("proibido"));
        }
        finally
        {
            LocaleResolver.Current = AppLocale.En;
        }
    }
}
