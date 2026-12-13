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
                ToggleCodeBlock(sb, ref inCodeBlock, ref inList);
                continue;
            }

            if (inCodeBlock)
            {
                sb.AppendLine(WebUtility.HtmlEncode(rawLine));
                continue;
            }

            AppendBlockLine(sb, rawLine.Trim(), ref inList);
        }

        CloseOpenBlocks(sb, inList, inCodeBlock);
        return sb.ToString();
    }

    private static void ToggleCodeBlock(StringBuilder sb, ref bool inCodeBlock, ref bool inList)
    {
        if (inList)
        {
            sb.AppendLine("</ul>");
            inList = false;
        }

        sb.AppendLine(inCodeBlock ? "</code></pre>" : "<pre><code>");
        inCodeBlock = !inCodeBlock;
    }

    private static void AppendBlockLine(StringBuilder sb, string trimmed, ref bool inList)
    {
        if (trimmed.Length == 0)
        {
            CloseListIfOpen(sb, ref inList);
            return;
        }

        if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            if (!inList)
            {
                sb.AppendLine("<ul>");
                inList = true;
            }

            sb.Append("<li>").Append(FormatInline(trimmed[2..])).AppendLine("</li>");
            return;
        }

        CloseListIfOpen(sb, ref inList);
        AppendHeadingOrParagraph(sb, trimmed);
    }

    private static void CloseListIfOpen(StringBuilder sb, ref bool inList)
    {
        if (inList)
        {
            sb.AppendLine("</ul>");
            inList = false;
        }
    }

    private static void AppendHeadingOrParagraph(StringBuilder sb, string trimmed)
    {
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

    private static void CloseOpenBlocks(StringBuilder sb, bool inList, bool inCodeBlock)
    {
        if (inList)
        {
            sb.AppendLine("</ul>");
        }

        if (inCodeBlock)
        {
            sb.AppendLine("</code></pre>");
        }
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
