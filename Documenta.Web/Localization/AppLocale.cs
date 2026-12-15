using System.Globalization;

namespace Documenta.Web.Localization;

/// <summary>
/// A supported UI locale: fallback chain plus ICU-independent formatting rules.
/// Chiseled .NET images run in globalization-invariant mode, so every format rule is explicit here
/// instead of relying on <see cref="CultureInfo"/> data.
/// </summary>
public sealed class AppLocale
{
    private static readonly NumberFormatInfo CommaDecimal = BuildNumberFormat(",", ".");
    private static readonly NumberFormatInfo DotDecimal = BuildNumberFormat(".", ",");

    public static AppLocale En { get; } = new()
    {
        Code = "en",
        ShortCode = "EN",
        Chain = ["en"],
        DatePattern = "MM/dd/yyyy",
        DateTimePattern = "MM/dd/yyyy hh:mm tt",
        Number = DotDecimal,
        CurrencySpace = false,
        PluralOneIncludesZero = false
    };

    public static AppLocale Es { get; } = new()
    {
        Code = "es",
        ShortCode = "ES",
        Chain = ["es", "en"],
        DatePattern = "dd/MM/yyyy",
        DateTimePattern = "dd/MM/yyyy HH:mm",
        Number = CommaDecimal,
        CurrencySpace = false,
        PluralOneIncludesZero = false
    };

    public static AppLocale EsAr { get; } = new()
    {
        Code = "es-AR",
        ShortCode = "ES-AR",
        Chain = ["es-AR", "es", "en"],
        DatePattern = "dd/MM/yyyy",
        DateTimePattern = "dd/MM/yyyy HH:mm",
        Number = CommaDecimal,
        CurrencySpace = true,
        PluralOneIncludesZero = false
    };

    public static AppLocale EsCl { get; } = new()
    {
        Code = "es-CL",
        ShortCode = "ES-CL",
        Chain = ["es-CL", "es", "en"],
        DatePattern = "dd-MM-yyyy",
        DateTimePattern = "dd-MM-yyyy HH:mm",
        Number = CommaDecimal,
        CurrencySpace = false,
        PluralOneIncludesZero = false
    };

    public static AppLocale PtBr { get; } = new()
    {
        Code = "pt-BR",
        ShortCode = "PT",
        Chain = ["pt-BR", "en"],
        DatePattern = "dd/MM/yyyy",
        DateTimePattern = "dd/MM/yyyy HH:mm",
        Number = CommaDecimal,
        CurrencySpace = true,
        PluralOneIncludesZero = true
    };

    /// <summary>All supported locales, in language-picker order.</summary>
    public static IReadOnlyList<AppLocale> All { get; } = [En, Es, EsAr, EsCl, PtBr];

    public required string Code { get; init; }

    public required string ShortCode { get; init; }

    /// <summary>Lookup order, most specific first (e.g. <c>es-AR → es → en</c>).</summary>
    public required IReadOnlyList<string> Chain { get; init; }

    public required string DatePattern { get; init; }

    public required string DateTimePattern { get; init; }

    public required NumberFormatInfo Number { get; init; }

    public required bool CurrencySpace { get; init; }

    /// <summary>CLDR: Portuguese treats 0 and 1 as the singular category.</summary>
    public required bool PluralOneIncludesZero { get; init; }

    /// <summary>Maps a BCP-47-ish tag to a supported locale, or <c>null</c> for unsupported languages.</summary>
    public static AppLocale? Match(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var tag = raw.Trim().Replace('_', '-');
        if (tag.Equals("es-AR", StringComparison.OrdinalIgnoreCase))
        {
            return EsAr;
        }

        if (tag.Equals("es-CL", StringComparison.OrdinalIgnoreCase))
        {
            return EsCl;
        }

        return LanguageOf(tag) switch
        {
            "es" => Es,
            "pt" => PtBr,
            "en" => En,
            _ => null
        };
    }

    public static AppLocale Normalize(string? raw) => Match(raw) ?? En;

    /// <summary>Picks the best supported locale from an <c>Accept-Language</c> header (q-values honoured).</summary>
    public static AppLocale FromAcceptLanguage(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return En;
        }

        var ranked = header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select((part, index) => (Tag: TagOf(part), Q: QualityOf(part), Index: index))
            .Where(x => x.Q > 0)
            .OrderByDescending(x => x.Q)
            .ThenBy(x => x.Index);

        foreach (var entry in ranked)
        {
            if (Match(entry.Tag) is { } locale)
            {
                return locale;
            }
        }

        return En;
    }

    public string FormatDate(DateTimeOffset value) => value.ToString(DatePattern, CultureInfo.InvariantCulture);

    public string FormatDateTime(DateTimeOffset value) => value.ToString(DateTimePattern, CultureInfo.InvariantCulture);

    public string FormatNumber(decimal value) => value.ToString("#,0.##########", Number);

    public string FormatCurrency(decimal value, string currencyCode)
    {
        var code = (currencyCode ?? string.Empty).Trim().ToUpperInvariant();
        var decimals = code == "CLP" ? 0 : 2;
        var amount = value.ToString("N" + decimals.ToString(CultureInfo.InvariantCulture), Number);
        var symbol = code switch
        {
            "ARS" or "CLP" => "$",
            "BRL" => "R$",
            "USD" => Code == "en" ? "$" : "US$",
            _ => code
        };

        return symbol.Length == 0
            ? amount
            : symbol + (CurrencySpace || symbol.Length > 2 ? " " : string.Empty) + amount;
    }

    private static string LanguageOf(string tag)
    {
        var dash = tag.IndexOf('-', StringComparison.Ordinal);
        return (dash < 0 ? tag : tag[..dash]).ToLowerInvariant();
    }

    private static string TagOf(string part)
    {
        var semi = part.IndexOf(';', StringComparison.Ordinal);
        return (semi < 0 ? part : part[..semi]).Trim();
    }

    private static double QualityOf(string part)
    {
        var semi = part.IndexOf(';', StringComparison.Ordinal);
        if (semi < 0)
        {
            return 1.0;
        }

        var param = part[(semi + 1)..].Trim();
        if (param.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(param[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out var q))
        {
            return q;
        }

        return 1.0;
    }

    private static NumberFormatInfo BuildNumberFormat(string decimalSeparator, string groupSeparator) =>
        NumberFormatInfo.ReadOnly(new NumberFormatInfo
        {
            NumberDecimalSeparator = decimalSeparator,
            NumberGroupSeparator = groupSeparator,
            CurrencyDecimalSeparator = decimalSeparator,
            CurrencyGroupSeparator = groupSeparator
        });
}
