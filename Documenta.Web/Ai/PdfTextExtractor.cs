using System.Text;
using UglyToad.PdfPig;

namespace Documenta.Web.Ai;

/// <summary>
/// Pure-.NET PDF text extractor backed by PdfPig (zero native dependencies, chiseled-container safe)
/// with automatic fallback to printable UTF-8 extraction for synthetic or partially malformed text PDFs.
/// </summary>
public static class PdfTextExtractor
{
    private static readonly string[] HighSignalTokens =
    [
        "policy", "póliza", "poliza", "apólice", "apolice", "certificado", "certificate", " art ", "art-",
        "cuit", "cuil", "rut:", "rut ", "cnpj", "cpf", "rfc", "nit:", "ruc:", "tax id",
        "valid until", "expires", "expiration", "vencimiento", "vigencia", "validade",
        "no repetición", "no repeticion", "f.931", "f931", "f30", "pila",
        "repse", "32-d", "sctr", "fgts", "cnd", "sin multas", "periodo", "período"
    ];

    public static bool IsImageContentType(string? contentType) =>
        !string.IsNullOrWhiteSpace(contentType)
        && contentType.Trim().StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    public static bool IsPdf(byte[] bytes, string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(contentType)
            && contentType.Contains("pdf", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return bytes.Length >= 5
            && bytes[0] == '%'
            && bytes[1] == 'P'
            && bytes[2] == 'D'
            && bytes[3] == 'F'
            && bytes[4] == '-';
    }

    public static string ExtractText(byte[] bytes, string? contentType, int maxChars = 16384)
    {
        if (bytes.Length == 0 || IsImageContentType(contentType))
        {
            return string.Empty;
        }

        if (IsPdf(bytes, contentType))
        {
            try
            {
                using var document = PdfDocument.Open(bytes);
                var sb = new StringBuilder();
                foreach (var page in document.GetPages().Take(8))
                {
                    var words = page.GetWords();
                    var pageText = words.Any()
                        ? string.Join(' ', words.Select(w => w.Text))
                        : page.Text;

                    if (!string.IsNullOrWhiteSpace(pageText))
                    {
                        if (sb.Length > 0)
                        {
                            sb.AppendLine();
                        }

                        sb.Append(pageText);
                        if (sb.Length >= maxChars)
                        {
                            break;
                        }
                    }
                }

                var extracted = sb.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(extracted))
                {
                    return extracted.Length > maxChars ? extracted[..maxChars] : extracted;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Fall back to printable text extraction for synthetic/malformed text PDFs.
            }
        }

        return ExtractPrintableUtf8(bytes, maxChars);
    }

    /// <summary>
    /// Extracts compact, whitespace-normalized, deduplicated text optimized for minimal LLM input tokens.
    /// Preserves the leading header block plus high-signal statutory lines when multi-page PDFs exceed <paramref name="maxChars"/>.
    /// </summary>
    public static string ExtractCompactForLlm(byte[] bytes, string? contentType, int maxChars = 3500)
    {
        var raw = ExtractText(bytes, contentType, maxChars: 65536);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var lines = raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedLines = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var collapsed = CollapseHorizontalWhitespace(line);
            if (collapsed.Length == 0)
            {
                continue;
            }

            // Deduplicate repeated boilerplate headers/footers (> 16 chars) across pages
            if (collapsed.Length > 16 && !seen.Add(collapsed))
            {
                continue;
            }

            normalizedLines.Add(collapsed);
        }

        var joined = string.Join('\n', normalizedLines);
        if (joined.Length <= maxChars)
        {
            return joined;
        }

        var headBudget = (int)(maxChars * 0.65);
        var sb = new StringBuilder(maxChars + 64);
        var idx = 0;
        while (idx < normalizedLines.Count && sb.Length + normalizedLines[idx].Length + 1 <= headBudget)
        {
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(normalizedLines[idx]);
            idx++;
        }

        for (var i = idx; i < normalizedLines.Count && sb.Length < maxChars; i++)
        {
            var candidate = normalizedLines[i];
            if (!IsHighSignalLine(candidate))
            {
                continue;
            }

            if (sb.Length + candidate.Length + 1 > maxChars)
            {
                break;
            }

            sb.Append('\n').Append(candidate);
        }

        return sb.Length > maxChars ? sb.ToString(0, maxChars) : sb.ToString();
    }

    private static bool IsHighSignalLine(string line)
    {
        foreach (var token in HighSignalTokens)
        {
            if (line.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string CollapseHorizontalWhitespace(string input)
    {
        var trimmed = input.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(trimmed.Length);
        var prevSpace = false;
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        return sb.ToString();
    }

    private static string ExtractPrintableUtf8(byte[] bytes, int maxChars)
    {
        var raw = Encoding.UTF8.GetString(bytes);
        var limit = Math.Min(raw.Length, maxChars);
        var sb = new StringBuilder(limit);
        for (var i = 0; i < limit; i++)
        {
            var ch = raw[i];
            if (ch is '\r' or '\n' or '\t' || (ch >= 32 && ch <= 126) || (ch >= 160 && ch <= 255))
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append(' ');
            }
        }

        return sb.ToString().Trim();
    }
}
