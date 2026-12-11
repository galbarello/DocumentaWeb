using System.Collections.Concurrent;

namespace Documenta.Infrastructure.Storage.Blobs;

public sealed class InMemoryBlobStorage(BlobStorageOptions? options = null) : IBlobStorage
{
    private readonly BlobStorageOptions _options = options ?? new BlobStorageOptions();
    private readonly ConcurrentDictionary<string, Entry> _blobs = new(StringComparer.Ordinal);

    private sealed record Entry(byte[] Bytes, string ContentType, string FileName, string Sha256Hex);

    public Task<bool> EnsureBucketAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(true);

    public async Task<StoredBlobResult> PutEvidenceAsync(
        string tenantId,
        Stream content,
        string fileName,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        var normalizedTenant = BlobStorageValidation.NormalizeTenantId(tenantId);
        var normalizedType = BlobStorageValidation.NormalizeContentType(contentType, _options);
        var safeFileName = BlobStorageValidation.SanitizeFileName(fileName);
        var (bytes, sha256) = await BlobStorageValidation.ReadAndHashAsync(content, _options.MaxFileSizeBytes, cancellationToken)
            .ConfigureAwait(false);

        var ext = BlobStorageValidation.ExtensionForContentType(normalizedType);
        var key = $"tenants/{normalizedTenant}/evidence/{sha256}{ext}";

        _blobs[key] = new Entry(bytes, normalizedType, safeFileName, sha256);

        return new StoredBlobResult(key, sha256, normalizedType, bytes.LongLength, safeFileName);
    }

    public Task<RetrievedBlob?> GetAsync(
        string tenantId,
        string storageKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BlobStorageValidation.EnsureStorageKeyBelongsToTenant(tenantId, storageKey);

        if (!_blobs.TryGetValue(storageKey, out var entry))
        {
            return Task.FromResult<RetrievedBlob?>(null);
        }

        var copy = new MemoryStream(entry.Bytes, writable: false);
        return Task.FromResult<RetrievedBlob?>(new RetrievedBlob(copy, entry.ContentType, entry.FileName, entry.Sha256Hex));
    }
}
