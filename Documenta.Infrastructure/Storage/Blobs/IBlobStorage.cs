namespace Documenta.Infrastructure.Storage.Blobs;

public interface IBlobStorage
{
    Task<bool> EnsureBucketAsync(CancellationToken cancellationToken = default);

    Task<StoredBlobResult> PutEvidenceAsync(
        string tenantId,
        Stream content,
        string fileName,
        string contentType,
        CancellationToken cancellationToken = default);

    Task<RetrievedBlob?> GetAsync(
        string tenantId,
        string storageKey,
        CancellationToken cancellationToken = default);
}
