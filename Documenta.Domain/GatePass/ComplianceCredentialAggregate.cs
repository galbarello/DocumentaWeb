using System.Text.RegularExpressions;
using Documenta.Infrastructure.Normalization;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed partial class ComplianceCredentialAggregate : AggregateRoot
{
    [GeneratedRegex(@"^\d{4}-(0[1-9]|1[0-2])$", RegexOptions.CultureInvariant)]
    private static partial Regex BillingPeriodRegex();

    private Guid _id;

    public override Guid Id => _id;
    public string TenantId { get; private set; } = string.Empty;
    public string ContractorOrgId { get; private set; } = string.Empty;
    public RuleSubjectScope SubjectScope { get; private set; }
    public string SubjectId { get; private set; } = string.Empty;
    public string RuleCode { get; private set; } = string.Empty;
    public string StorageKey { get; private set; } = string.Empty;
    public string Sha256Hex { get; private set; } = string.Empty;
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public string? PolicyNumber { get; private set; }
    public DateTimeOffset IssuedAtUtc { get; private set; }
    public DateTimeOffset? ExpiresAtUtc { get; private set; }
    public string? BillingPeriod { get; private set; }
    public CredentialStatus Status { get; private set; } = CredentialStatus.Submitted;
    public string SubmittedByActorId { get; private set; } = string.Empty;
    public string? ReviewNotes { get; private set; }

    public ComplianceCredentialAggregate()
    {
    }

    public static ComplianceCredentialAggregate Submit(
        Guid credentialId,
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope subjectScope,
        string subjectId,
        string ruleCode,
        string storageKey,
        string sha256Hex,
        string fileName,
        string contentType,
        string? policyNumber,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset? expiresAtUtc,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null,
        string? billingPeriod = null)
    {
        if (credentialId == Guid.Empty)
        {
            throw DomainError.Named("empty-id", "Credential ID cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(contractorOrgId))
        {
            throw DomainError.Named("empty-contractor-org-id", "Contractor organization ID is required.");
        }

        if (string.IsNullOrWhiteSpace(subjectId))
        {
            throw DomainError.Named("empty-subject-id", "Subject ID is required.");
        }

        if (string.IsNullOrWhiteSpace(ruleCode))
        {
            throw DomainError.Named("empty-rule-code", "Rule code is required.");
        }

        if (string.IsNullOrWhiteSpace(storageKey) || string.IsNullOrWhiteSpace(sha256Hex))
        {
            throw DomainError.Named("missing-evidence", "Evidence storage key and SHA-256 hash are required.");
        }

        if (expiresAtUtc is not null && expiresAtUtc <= issuedAtUtc)
        {
            throw DomainError.Named("invalid-expiry-date", "Expiration date must be after issue date.");
        }

        var normalizedPeriod = string.IsNullOrWhiteSpace(billingPeriod) ? null : billingPeriod.Trim();
        if (normalizedPeriod is not null && !BillingPeriodRegex().IsMatch(normalizedPeriod))
        {
            throw DomainError.Named("invalid-billing-period", "BillingPeriod must follow YYYY-MM format (e.g. 2026-11).");
        }

        var aggregate = new ComplianceCredentialAggregate();
        aggregate.ApplyChange(new CredentialSubmittedEvent
        {
            CredentialId = credentialId,
            TenantId = SlugNormalizer.Normalize(tenantId),
            ContractorOrgId = SlugNormalizer.Normalize(contractorOrgId),
            SubjectScope = subjectScope,
            SubjectId = subjectId.Trim(),
            RuleCode = ruleCode.Trim().ToUpperInvariant(),
            StorageKey = storageKey.Trim(),
            Sha256Hex = SlugNormalizer.Normalize(sha256Hex),
            FileName = string.IsNullOrWhiteSpace(fileName) ? "evidence" : fileName.Trim(),
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType.Trim(),
            PolicyNumber = string.IsNullOrWhiteSpace(policyNumber) ? null : policyNumber.Trim(),
            IssuedAtUtc = issuedAtUtc,
            ExpiresAtUtc = expiresAtUtc,
            BillingPeriod = normalizedPeriod,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
        return aggregate;
    }

    public void Approve(
        DateTimeOffset? verifiedExpiresAtUtc,
        string? notes,
        TenantActorContext actor,
        bool enforceFourEyes = true,
        DateTimeOffset? timestampUtc = null)
    {
        if (Status == CredentialStatus.Revoked)
        {
            throw DomainError.Named("credential-revoked", "Revoked credentials cannot be approved.");
        }

        if (Status == CredentialStatus.Approved)
        {
            throw DomainError.Named("already-approved", "Credential is already approved.");
        }

        if (enforceFourEyes
            && !string.IsNullOrWhiteSpace(SubmittedByActorId)
            && string.Equals(SubmittedByActorId, actor.ActorId, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainError.Named(
                "four-eyes-violation",
                "Actor '{0}' submitted this credential and cannot self-approve it.",
                actor.DisplayName);
        }

        var effectiveExpiry = verifiedExpiresAtUtc ?? ExpiresAtUtc;
        if (effectiveExpiry is not null && effectiveExpiry <= IssuedAtUtc)
        {
            throw DomainError.Named("invalid-expiry-date", "Verified expiration date must be after issue date.");
        }

        ApplyChange(new CredentialApprovedEvent
        {
            CredentialId = _id,
            TenantId = TenantId,
            VerifiedExpiresAtUtc = effectiveExpiry,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    public void Reject(string reason, TenantActorContext actor, DateTimeOffset? timestampUtc = null)
    {
        if (Status != CredentialStatus.Submitted)
        {
            throw DomainError.Named("not-submitted", "Only submitted credentials can be rejected.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw DomainError.Named("empty-reason", "A rejection reason is mandatory.");
        }

        ApplyChange(new CredentialRejectedEvent
        {
            CredentialId = _id,
            TenantId = TenantId,
            Reason = reason.Trim(),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    public void Revoke(string reason, TenantActorContext actor, DateTimeOffset? timestampUtc = null)
    {
        if (Status == CredentialStatus.Revoked)
        {
            throw DomainError.Named("already-revoked", "Credential is already revoked.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw DomainError.Named("empty-reason", "A revocation reason is mandatory.");
        }

        ApplyChange(new CredentialRevokedEvent
        {
            CredentialId = _id,
            TenantId = TenantId,
            Reason = reason.Trim(),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    private void Apply(CredentialSubmittedEvent e)
    {
        _id = e.CredentialId;
        TenantId = e.TenantId;
        ContractorOrgId = e.ContractorOrgId;
        SubjectScope = e.SubjectScope;
        SubjectId = e.SubjectId;
        RuleCode = e.RuleCode;
        StorageKey = e.StorageKey;
        Sha256Hex = e.Sha256Hex;
        FileName = e.FileName;
        ContentType = e.ContentType;
        PolicyNumber = e.PolicyNumber;
        IssuedAtUtc = e.IssuedAtUtc;
        ExpiresAtUtc = e.ExpiresAtUtc;
        BillingPeriod = e.BillingPeriod;
        Status = CredentialStatus.Submitted;
        SubmittedByActorId = e.ActorId;
        ReviewNotes = null;
    }

    private void Apply(CredentialApprovedEvent e)
    {
        Status = CredentialStatus.Approved;
        if (e.VerifiedExpiresAtUtc is not null)
        {
            ExpiresAtUtc = e.VerifiedExpiresAtUtc;
        }
        ReviewNotes = e.Notes;
    }

    private void Apply(CredentialRejectedEvent e)
    {
        Status = CredentialStatus.Rejected;
        ReviewNotes = e.Reason;
    }

    private void Apply(CredentialRevokedEvent e)
    {
        Status = CredentialStatus.Revoked;
        ReviewNotes = e.Reason;
    }
}
