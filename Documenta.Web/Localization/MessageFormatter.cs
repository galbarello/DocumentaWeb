using System.Globalization;
using System.Text;

namespace Documenta.Web.Localization;

/// <summary>
/// Minimal ICU MessageFormat subset: <c>{name}</c> arguments (numbers and dates are formatted per locale) and
/// <c>{count, plural, =0 {..} one {..} other {..}}</c> with <c>#</c> as the formatted number. Unknown arguments
/// are left untouched so a missing value is visible instead of silently blank.
/// </summary>
public static class MessageFormatter
{
    public static string Format(string pattern, IReadOnlyDictionary<string, object?>? args, AppLocale locale)
    {
        if (pattern.IndexOf('{', StringComparison.Ordinal) < 0)
        {
            return pattern;
        }

        var sb = new StringBuilder(pattern.Length + 16);
        var i = 0;
        while (i < pattern.Length)
        {
            if (pattern[i] != '{')
            {
                sb.Append(pattern[i]);
                i++;
                continue;
            }

            var end = FindClosingBrace(pattern, i);
            if (end < 0)
            {
                sb.Append(pattern, i, pattern.Length - i);
                break;
            }

            sb.Append(RenderArgument(pattern[(i + 1)..end], args, locale, pattern[i..(end + 1)]));
            i = end + 1;
        }

        return sb.ToString();
    }

    private static int FindClosingBrace(string s, int open)
    {
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            if (s[i] == '{')
            {
                depth++;
            }
            else if (s[i] == '}' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static string RenderArgument(string inner, IReadOnlyDictionary<string, object?>? args, AppLocale locale, string original)
    {
        var comma = inner.IndexOf(',', StringComparison.Ordinal);
        var name = (comma < 0 ? inner : inner[..comma]).Trim();
        if (args is null || !args.TryGetValue(name, out var value) || value is null)
        {
            return original;
        }

        if (comma < 0)
        {
            return FormatValue(value, locale);
        }

        var rest = inner[(comma + 1)..].TrimStart();
        const string pluralPrefix = "plural,";
        if (!rest.StartsWith(pluralPrefix, StringComparison.Ordinal))
        {
            return original;
        }

        return RenderPlural(rest[pluralPrefix.Length..], value, args, locale) ?? original;
    }

    private static string FormatValue(object value, AppLocale locale) => value switch
    {
        DateTimeOffset dto => locale.FormatDate(dto),
        DateTime dt => locale.FormatDate(new DateTimeOffset(dt)),
        _ when TryToDecimal(value, out var number) => locale.FormatNumber(number),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
    };

    private static bool TryToDecimal(object value, out decimal number)
    {
        switch (value)
        {
            case int or long or short or byte or decimal or float or double:
                number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                return true;
            default:
                number = 0;
                return false;
        }
    }

    private static string? RenderPlural(string selectors, object value, IReadOnlyDictionary<string, object?> args, AppLocale locale)
    {
        if (!TryToDecimal(value, out var n))
        {
            return null;
        }

        var cases = ParseCases(selectors);
        string? chosen;
        if (!cases.TryGetValue("=" + n.ToString(CultureInfo.InvariantCulture), out chosen)
            && !cases.TryGetValue(PluralCategory(locale, n), out chosen)
            && !cases.TryGetValue("other", out chosen))
        {
            return null;
        }

        return Format(chosen.Replace("#", locale.FormatNumber(n), StringComparison.Ordinal), args, locale);
    }

    private static string PluralCategory(AppLocale locale, decimal n)
    {
        if (n != decimal.Truncate(n))
        {
            return "other";
        }

        var isOne = n == 1 || (locale.PluralOneIncludesZero && n == 0);
        return isOne ? "one" : "other";
    }

    private static Dictionary<string, string> ParseCases(string s)
    {
        var cases = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }

            var start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '{')
            {
                i++;
            }

            var selector = s[start..i];
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }

            if (selector.Length == 0 || i >= s.Length || s[i] != '{')
            {
                break;
            }

            var end = FindClosingBrace(s, i);
            if (end < 0)
            {
                break;
            }

            cases[selector] = s[(i + 1)..end];
            i = end + 1;
        }

        return cases;
    }
}
