using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage.Blobs;

namespace Documenta.Web.Ai;

public sealed class CredentialPreVerificationCoordinator(
    IGatePassReadStore readStore,
    IBlobStorage blobStorage,
    IDocumentPreVerifier verifier,
    IDocumentPreVerificationStore preVerificationStore,
    IConfiguration? configuration = null,
    IEntitlementEvaluator? entitlements = null)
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

        DocumentPreVerificationResult result;
        if (entitlements is not null && verifier is not LocalHeuristicPreVerifier)
        {
            var eff = await entitlements.ResolveAsync(tenantId, ct: ct).ConfigureAwait(false);
            var canUseByoai = eff.HasFeature(EntitlementFeature.ByoaiCustomKey) && !eff.IsPilotExpired;
            var canUseManaged = await entitlements.TryConsumeManagedOcrDocAsync(tenantId, ct: ct).ConfigureAwait(false);
            if (!canUseByoai && !canUseManaged)
            {
                var fallback = await new LocalHeuristicPreVerifier().AnalyzeAsync(request, ct).ConfigureAwait(false);
                result = fallback with { OptimizationApplied = "entitlement-ocr-cap-tier0" };
            }
            else
            {
                result = await verifier.AnalyzeAsync(request, ct).ConfigureAwait(false);
            }
        }
        else
        {
            result = await verifier.AnalyzeAsync(request, ct).ConfigureAwait(false);
        }
        result = ApplyStatutoryClauseChecks(result, credential, contentBytes);
        await preVerificationStore.SaveAsync(result, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// AR-/CL- rules: deterministic clause, host CUIT/RUT and billing-period checks (zero LLM tokens).
    /// Host tax ID comes from <c>Latam:HostTaxIds:{tenantId}</c>; when unset the host check is skipped.
    /// </summary>
    private DocumentPreVerificationResult ApplyStatutoryClauseChecks(
        DocumentPreVerificationResult result,
        ComplianceCredentialView credential,
        byte[] contentBytes)
    {
        var rule = credential.RuleCode ?? string.Empty;
        var cc = rule.Length >= 3 && rule[2] == '-' ? rule[..2].ToUpperInvariant() : string.Empty;
        if (cc is not ("AR" or "CL") || contentBytes.Length == 0)
        {
            return result;
        }

        var text = PdfTextExtractor.ExtractText(contentBytes, credential.ContentType);
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var hostTaxId = configuration?[$"Latam:HostTaxIds:{credential.TenantId}"];
        var report = StatutoryClauseAnalyzer.Analyze(cc, text, hostTaxId, credential.BillingPeriod, rule);
        if (report.IsClean)
        {
            return result;
        }

        var mismatches = result.Mismatches.Concat(report.Findings).ToList();
        return result with
        {
            Mismatches = mismatches,
            Summary = $"{result.Summary} Statutory check flagged {report.Findings.Count} issue(s)."
        };
    }
}
