namespace Documenta.Web.Localization;

public interface IUiLocalizer
{
    /// <summary>Active BCP-47 code: <c>en</c>, <c>es</c>, <c>es-AR</c>, <c>es-CL</c> or <c>pt-BR</c>.</summary>
    string Language { get; }

    string ShortCode { get; }

    AppLocale Locale { get; }

    IReadOnlyList<AppLocale> Supported { get; }

    event Action? Changed;

    void SetLanguage(string language);

    /// <summary>Cycles through <see cref="Supported"/> in order.</summary>
    void ToggleLanguage();

    string T(string key);

    string T(string key, IReadOnlyDictionary<string, object?> args);

    string FormatDate(DateTimeOffset value);

    string FormatNumber(decimal value);

    string FormatCurrency(decimal value, string currencyCode);
}

public sealed class UiLocalizer(LocaleCatalog? catalog = null) : IUiLocalizer
{
    private readonly LocaleCatalog _catalog = catalog ?? LocaleCatalog.Default;

    public AppLocale Locale { get; private set; } = AppLocale.En;

    public string Language => Locale.Code;

    public string ShortCode => Locale.ShortCode;

    public IReadOnlyList<AppLocale> Supported => AppLocale.All;

    public event Action? Changed;

    public void SetLanguage(string language)
    {
        var next = AppLocale.Normalize(language);
        if (ReferenceEquals(Locale, next))
        {
            return;
        }

        Locale = next;
        Changed?.Invoke();
    }

    public void ToggleLanguage()
    {
        var all = AppLocale.All;
        var index = 0;
        for (var i = 0; i < all.Count; i++)
        {
            if (ReferenceEquals(all[i], Locale))
            {
                index = i;
                break;
            }
        }

        SetLanguage(all[(index + 1) % all.Count].Code);
    }

    public string T(string key) =>
        _catalog.TryGet(Locale, key, out var text) ? text : key;

    public string T(string key, IReadOnlyDictionary<string, object?> args) =>
        _catalog.TryGet(Locale, key, out var text) ? MessageFormatter.Format(text, args, Locale) : key;

    public string FormatDate(DateTimeOffset value) => Locale.FormatDate(value);

    public string FormatNumber(decimal value) => Locale.FormatNumber(value);

    public string FormatCurrency(decimal value, string currencyCode) => Locale.FormatCurrency(value, currencyCode);
}
