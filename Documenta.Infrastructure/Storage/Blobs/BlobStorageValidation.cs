using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Documenta.Infrastructure.Domain;

namespace Documenta.Infrastructure.Storage.Blobs;

public static partial class BlobStorageValidation
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$")]
    private static partial Regex TenantSlugRegex();

    public static string NormalizeTenantId(string tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID cannot be empty.");
        }

        var normalized = tenantId.Trim().ToLowerInvariant();
        if (!TenantSlugRegex().IsMatch(normalized))
        {
            throw DomainError.Named(
                "invalid-tenant-id",
                "Tenant ID '{0}' must contain only lowercase letters, digits, and hyphens.",
                tenantId);
        }

        return normalized;
    }

    public static string GetTenantPrefix(string tenantId) =>
        $"tenants/{NormalizeTenantId(tenantId)}/";

    public static void EnsureStorageKeyBelongsToTenant(string tenantId, string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            throw DomainError.Named("invalid-storage-key", "Storage key cannot be empty.");
        }

        if (storageKey.Contains("..", StringComparison.Ordinal) || storageKey.Contains('\\', StringComparison.Ordinal))
        {
            throw DomainError.Named("invalid-storage-key", "Storage key contains forbidden path characters.");
        }

        var prefix = GetTenantPrefix(tenantId);
        if (!storageKey.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Storage key does not belong to tenant '{0}'.",
                NormalizeTenantId(tenantId));
        }
    }

    public static string NormalizeContentType(string contentType, BlobStorageOptions options)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            throw DomainError.Named("unsupported-media-type", "Content type is required.");
        }

        var normalized = contentType.Split(';')[0].Trim().ToLowerInvariant();
        if (!options.AllowedContentTypes.Contains(normalized))
        {
            throw DomainError.Named(
                "unsupported-media-type",
                "Content type '{0}' is not allowed for compliance evidence.",
                normalized);
        }

        return normalized;
    }

    public static string SanitizeFileName(string fileName)
    {
        var baseName = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "evidence" : fileName.Trim());
        return string.IsNullOrWhiteSpace(baseName) ? "evidence" : baseName;
    }

    public static string ExtensionForContentType(string contentType) => contentType switch
    {
        "application/pdf" => ".pdf",
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/webp" => ".webp",
        _ => ".bin"
    };

    public static async Task<(byte[] Bytes, string Sha256Hex)> ReadAndHashAsync(
        Stream stream,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw DomainError.Named(
                    "file-too-large",
                    "Uploaded evidence exceeds the maximum allowed size of {0} bytes.",
                    maxBytes);
            }

            buffer.Write(chunk, 0, read);
        }

        if (total == 0)
        {
            throw DomainError.Named("empty-file", "Uploaded evidence file cannot be empty.");
        }

        var bytes = buffer.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return (bytes, hash);
    }
}
