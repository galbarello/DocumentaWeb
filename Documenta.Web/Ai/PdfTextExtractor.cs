using System.Text;
using UglyToad.PdfPig;

namespace Documenta.Web.Ai;

/// <summary>
/// Pure-.NET PDF text extractor backed by PdfPig (zero native dependencies, chiseled-container safe)
/// with automatic fallback to printable UTF-8 extraction for synthetic or partially malformed text PDFs.
/// </summary>
public static class PdfTextExtractor
{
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
                foreach (var page in document.GetPages().Take(6))
                {
                    if (!string.IsNullOrWhiteSpace(page.Text))
                    {
                        if (sb.Length > 0)
                        {
                            sb.AppendLine();
                        }

                        sb.Append(page.Text);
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
