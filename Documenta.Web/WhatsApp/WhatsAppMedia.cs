using System.Text.Json;
using System.Text.RegularExpressions;

namespace Documenta.Web;

public sealed record MediaFetchResult(bool Success, byte[] Bytes, string ContentType, string? RejectCode)
{
    public static MediaFetchResult Ok(byte[] bytes, string contentType) => new(true, bytes, contentType, null);

    public static MediaFetchResult Reject(string code) => new(false, [], string.Empty, code);
}

public interface IWhatsAppMediaSource
{
    Task<MediaFetchResult> FetchAsync(string mediaId, CancellationToken ct = default);
}

/// <summary>Placeholder malware scanning seam. The default implementation accepts everything (see ADR-0024 for ClamAV phase).</summary>
public interface IMalwareScanner
{
    Task<bool> IsCleanAsync(byte[] content, CancellationToken ct = default);
}

public sealed class NoOpMalwareScanner : IMalwareScanner
{
    public Task<bool> IsCleanAsync(byte[] content, CancellationToken ct = default) => Task.FromResult(true);
}

/// <summary>Detects the real file type from magic bytes. The declared MIME type is never trusted.</summary>
public static class MediaSniffer
{
    public static string? Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 5 && b[0] == '%' && b[1] == 'P' && b[2] == 'D' && b[3] == 'F' && b[4] == '-')
        {
            return "application/pdf";
        }

        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G' && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
        {
            return "image/png";
        }

        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
        {
            return "image/webp";
        }

        return null;
    }

    public static string Extension(string contentType) => contentType switch
    {
        "application/pdf" => ".pdf",
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/webp" => ".webp",
        _ => ".bin"
    };
}

/// <summary>
/// WhatsApp Cloud API media downloader: two-step Graph lookup, https + host allow-list (SSRF guard),
/// no redirects, streaming size cap, magic-byte type detection.
/// </summary>
public sealed partial class WhatsAppMediaDownloader(
    HttpClient http,
    string accessToken,
    long maxBytes,
    IReadOnlyList<string>? allowedHostSuffixes = null,
    string graphVersion = "v21.0",
    TimeSpan? timeout = null) : IWhatsAppMediaSource
{
    private static readonly string[] DefaultHosts = ["fbcdn.net", "whatsapp.net", "fbsbx.com"];

    private readonly IReadOnlyList<string> _hosts = allowedHostSuffixes is { Count: > 0 } ? allowedHostSuffixes : DefaultHosts;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex MediaIdRegex();

    public async Task<MediaFetchResult> FetchAsync(string mediaId, CancellationToken ct = default)
    {
        if (!MediaIdRegex().IsMatch(mediaId ?? string.Empty))
        {
            return MediaFetchResult.Reject("invalid-media-id");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
        try
        {
            using var metaReq = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/{graphVersion}/{mediaId}");
            metaReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var metaResp = await http.SendAsync(metaReq, cts.Token).ConfigureAwait(false);
            if (!metaResp.IsSuccessStatusCode)
            {
                return MediaFetchResult.Reject("meta-lookup-failed");
            }

            using var doc = await JsonDocument.ParseAsync(
                await metaResp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false), cancellationToken: cts.Token).ConfigureAwait(false);
            var urlText = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
            if (doc.RootElement.TryGetProperty("file_size", out var fs) && fs.TryGetInt64(out var declared) && declared > maxBytes)
            {
                return MediaFetchResult.Reject("too-large");
            }

            if (!IsAllowedUrl(urlText, out var url))
            {
                return MediaFetchResult.Reject("host-not-allowed");
            }

            return await DownloadAsync(url!, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return MediaFetchResult.Reject("download-error");
        }
    }

    private async Task<MediaFetchResult> DownloadAsync(Uri url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return MediaFetchResult.Reject("download-failed");
        }

        if (resp.Content.Headers.ContentLength is > 0 and var len && len > maxBytes)
        {
            return MediaFetchResult.Reject("too-large");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                return MediaFetchResult.Reject("too-large");
            }

            ms.Write(buffer, 0, read);
        }

        var bytes = ms.ToArray();
        var sniffed = MediaSniffer.Detect(bytes);
        return sniffed is null ? MediaFetchResult.Reject("unsupported-type") : MediaFetchResult.Ok(bytes, sniffed);
    }

    private bool IsAllowedUrl(string? text, out Uri? uri)
    {
        uri = null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var host = parsed.Host.ToLowerInvariant();
        if (!_hosts.Any(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal)))
        {
            return false;
        }

        uri = parsed;
        return true;
    }
}

/// <summary>Used when no WhatsApp access token is configured.</summary>
public sealed class UnavailableMediaSource : IWhatsAppMediaSource
{
    public Task<MediaFetchResult> FetchAsync(string mediaId, CancellationToken ct = default) =>
        Task.FromResult(MediaFetchResult.Reject("media-not-configured"));
}

internal static class MediaText
{
    public static string Describe(string contentType, int bytes) =>
        $"{Extension(contentType)} {Math.Max(1, bytes / 1024).ToString(System.Globalization.CultureInfo.InvariantCulture)} KB";

    private static string Extension(string ct) => MediaSniffer.Extension(ct).TrimStart('.').ToUpperInvariant();
}
