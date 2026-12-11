using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;

namespace Documenta.Infrastructure.Storage.Blobs;

public sealed class S3BlobStorage : IBlobStorage, IDisposable
{
    private readonly IAmazonS3 _client;
    private readonly BlobStorageOptions _options;
    private readonly bool _ownsClient;

    public S3BlobStorage(BlobStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _client = CreateClient(options);
        _ownsClient = true;
    }

    public S3BlobStorage(IAmazonS3 client, BlobStorageOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _options = options ?? new BlobStorageOptions();
        _ownsClient = false;
    }

    public async Task<bool> EnsureBucketAsync(CancellationToken cancellationToken = default)
    {
        var exists = await AmazonS3Util.DoesS3BucketExistV2Async(_client, _options.BucketName)
            .ConfigureAwait(false);
        if (exists)
        {
            return true;
        }

        try
        {
            await _client.PutBucketAsync(new PutBucketRequest
            {
                BucketName = _options.BucketName,
                UseClientRegion = true
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
            // Concurrent creation succeeded
        }

        return true;
    }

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

        using var uploadStream = new MemoryStream(bytes, writable: false);
        var request = new PutObjectRequest
        {
            BucketName = _options.BucketName,
            Key = key,
            InputStream = uploadStream,
            ContentType = normalizedType,
            AutoCloseStream = false
        };
        request.Metadata["sha256"] = sha256;
        request.Metadata["filename"] = safeFileName;
        request.Metadata["tenant"] = normalizedTenant;

        await _client.PutObjectAsync(request, cancellationToken).ConfigureAwait(false);

        return new StoredBlobResult(key, sha256, normalizedType, bytes.LongLength, safeFileName);
    }

    public async Task<RetrievedBlob?> GetAsync(
        string tenantId,
        string storageKey,
        CancellationToken cancellationToken = default)
    {
        BlobStorageValidation.EnsureStorageKeyBelongsToTenant(tenantId, storageKey);

        try
        {
            using var response = await _client.GetObjectAsync(new GetObjectRequest
            {
                BucketName = _options.BucketName,
                Key = storageKey
            }, cancellationToken).ConfigureAwait(false);

            var memory = new MemoryStream();
            await response.ResponseStream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
            memory.Position = 0;

            var fileName = response.Metadata["x-amz-meta-filename"]
                ?? response.Metadata["filename"]
                ?? Path.GetFileName(storageKey);
            var sha256 = response.Metadata["x-amz-meta-sha256"]
                ?? response.Metadata["sha256"];

            return new RetrievedBlob(
                memory,
                response.Headers.ContentType ?? "application/octet-stream",
                fileName,
                sha256);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound || ex.ErrorCode == "NoSuchKey")
        {
            return null;
        }
    }

    private static AmazonS3Client CreateClient(BlobStorageOptions options)
    {
        var config = new AmazonS3Config
        {
            ForcePathStyle = options.ForcePathStyle
        };

        if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
        {
            config.ServiceURL = options.ServiceUrl;
            config.AuthenticationRegion = options.Region;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }

        if (!string.IsNullOrWhiteSpace(options.AccessKey) && !string.IsNullOrWhiteSpace(options.SecretKey))
        {
            var creds = new BasicAWSCredentials(options.AccessKey, options.SecretKey);
            return new AmazonS3Client(creds, config);
        }

        return new AmazonS3Client(config);
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }
}
