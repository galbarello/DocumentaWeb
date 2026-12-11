namespace Documenta.Infrastructure.Storage.Blobs;

public sealed record StoredBlobResult(
    string StorageKey,
    string Sha256Hex,
    string ContentType,
    long SizeBytes,
    string FileName);

public sealed record RetrievedBlob(
    Stream Content,
    string ContentType,
    string FileName,
    string? Sha256Hex) : IDisposable, IAsyncDisposable
{
    public void Dispose() => Content.Dispose();
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

public sealed class BlobStorageOptions
{
    public const string SectionName = "BlobStorage";

    public string ServiceUrl { get; set; } = string.Empty;
    public string BucketName { get; set; } = "documenta-evidence";
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string Region { get; set; } = "us-east-1";
    public bool ForcePathStyle { get; set; } = true;
    public long MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024; // 10 MB

    public HashSet<string> AllowedContentTypes { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf",
        "image/jpeg",
        "image/png",
        "image/webp"
    };

    public bool UsesS3 => !string.IsNullOrWhiteSpace(ServiceUrl) || !string.IsNullOrWhiteSpace(AccessKey);
}
