using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage.Blobs;

namespace Documenta.Web.Ai;

public sealed class CredentialPreVerificationCoordinator(
    IGatePassReadStore readStore,
    IBlobStorage blobStorage,
    IDocumentPreVerifier verifier,
    IDocumentPreVerificationStore preVerificationStore)
{
    private const int MaxAnalyzedBytes = 4 * 1024 * 1024;

    public async Task<DocumentPreVerificationResult> PreVerifyCredentialAsync(
        string tenantId,
        Guid credentialId,
        CancellationToken ct = default)
    {
        var credential = await readStore.GetCredentialByIdAsync(tenantId, credentialId, ct).ConfigureAwait(false);
        if (credential is null)
        {
            throw DomainError.Named("credential-not-found", "Credential '{0}' was not found.", credentialId);
        }

        byte[] contentBytes = [];
        if (!string.IsNullOrWhiteSpace(credential.StorageKey))
        {
            try
            {
                await using var blob = await blobStorage.GetAsync(tenantId, credential.StorageKey, ct).ConfigureAwait(false);
                if (blob is not null)
                {
                    using var ms = new MemoryStream();
                    var buffer = new byte[8192];
                    int read;
                    while ((read = await blob.Content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0
                        && ms.Length < MaxAnalyzedBytes)
                    {
                        var toWrite = (int)Math.Min(read, MaxAnalyzedBytes - ms.Length);
                        ms.Write(buffer, 0, toWrite);
                    }

                    contentBytes = ms.ToArray();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Seeded placeholder credentials may not have an underlying binary blob; proceed with empty bytes.
                contentBytes = [];
            }
        }

        var request = new DocumentPreVerificationRequest(
            CredentialId: credential.Id,
            TenantId: credential.TenantId,
            RuleCode: credential.RuleCode,
            FileName: credential.FileName,
            ContentType: credential.ContentType,
            ContentBytes: contentBytes,
            SubmittedPolicyNumber: credential.PolicyNumber,
            SubmittedExpiresAtUtc: credential.ExpiresAtUtc,
            ExpectedSubjectLabel: credential.SubjectId,
            ContentSha256Hex: credential.Sha256Hex);

        var result = await verifier.AnalyzeAsync(request, ct).ConfigureAwait(false);
        await preVerificationStore.SaveAsync(result, ct).ConfigureAwait(false);
        return result;
    }
}
