using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Documenta.Web;

public static partial class MarkdownFormatter
{
    public static string ToSafeHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return "<p class=\"muted\">No content yet.</p>";
        }

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        var inCodeBlock = false;
        var inList = false;

        foreach (var rawLine in lines)
        {
            if (rawLine.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (inList)
                {
                    sb.AppendLine("</ul>");
                    inList = false;
                }

                if (!inCodeBlock)
                {
                    sb.AppendLine("<pre><code>");
                    inCodeBlock = true;
                }
                else
                {
                    sb.AppendLine("</code></pre>");
                    inCodeBlock = false;
                }

                continue;
            }

            if (inCodeBlock)
            {
                sb.AppendLine(WebUtility.HtmlEncode(rawLine));
                continue;
            }

            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                if (inList)
                {
                    sb.AppendLine("</ul>");
                    inList = false;
                }

                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                if (!inList)
                {
                    sb.AppendLine("<ul>");
                    inList = true;
                }

                sb.Append("<li>").Append(FormatInline(trimmed[2..])).AppendLine("</li>");
                continue;
            }

            if (inList)
            {
                sb.AppendLine("</ul>");
                inList = false;
            }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                sb.Append("<h3>").Append(FormatInline(trimmed[4..])).AppendLine("</h3>");
            }
            else if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                sb.Append("<h2>").Append(FormatInline(trimmed[3..])).AppendLine("</h2>");
            }
            else if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                sb.Append("<h1>").Append(FormatInline(trimmed[2..])).AppendLine("</h1>");
            }
            else
            {
                sb.Append("<p>").Append(FormatInline(trimmed)).AppendLine("</p>");
            }
        }

        if (inList)
        {
            sb.AppendLine("</ul>");
        }

        if (inCodeBlock)
        {
            sb.AppendLine("</code></pre>");
        }

        return sb.ToString();
    }

    private static string FormatInline(string text)
    {
        var encoded = WebUtility.HtmlEncode(text);
        encoded = InlineCodeRegex().Replace(encoded, "<code>$1</code>");
        encoded = BoldRegex().Replace(encoded, "<strong>$1</strong>");
        encoded = ItalicRegex().Replace(encoded, "<em>$1</em>");
        return encoded;
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"\*\*([^*]+)\*\*")]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"\*([^*]+)\*")]
    private static partial Regex ItalicRegex();
}
