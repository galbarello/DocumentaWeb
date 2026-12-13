using Documenta.Infrastructure.Normalization;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed record TemporaryWaiver(
    string RuleCode,
    DateTimeOffset ExpiresAtUtc,
    string Justification,
    string GrantedByActorId,
    string GrantedByDisplayName,
    DateTimeOffset GrantedAtUtc);

public sealed class ContractorWorkerAggregate : AggregateRoot
{
    public static readonly TimeSpan MaxWaiverDuration = TimeSpan.FromHours(72);

    private Guid _id;
    private readonly HashSet<string> _profileCodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TemporaryWaiver> _waivers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, PolicyAcknowledgement> _policyAcknowledgements = [];

    public override Guid Id => _id;
    public string TenantId { get; private set; } = string.Empty;
    public string ContractorOrgId { get; private set; } = string.Empty;
    public string FullName { get; private set; } = string.Empty;
    public string DocumentNumber { get; private set; } = string.Empty;
    public string? PhotoStorageKey { get; private set; }
    public SubjectStatus Status { get; private set; } = SubjectStatus.Active;
    public int BadgeVersion { get; private set; } = 1;
    public IReadOnlyCollection<string> AssignedProfileCodes => _profileCodes;
    public IReadOnlyCollection<TemporaryWaiver> Waivers => _waivers.Values;
    public IReadOnlyCollection<PolicyAcknowledgement> PolicyAcknowledgements => _policyAcknowledgements.Values;

    public ContractorWorkerAggregate()
    {
    }

    public static ContractorWorkerAggregate Register(
        Guid workerId,
        string tenantId,
        string contractorOrgId,
        string fullName,
        string documentNumber,
        IEnumerable<string> profileCodes,
        string? photoStorageKey,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (workerId == Guid.Empty)
        {
            throw DomainError.Named("empty-id", "Worker ID cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(contractorOrgId))
        {
            throw DomainError.Named("empty-contractor-org-id", "Contractor organization ID is required.");
        }

        if (string.IsNullOrWhiteSpace(fullName))
        {
            throw DomainError.Named("empty-worker-name", "Worker full name is required.");
        }

        if (string.IsNullOrWhiteSpace(documentNumber))
        {
            throw DomainError.Named("empty-document-number", "Worker identification document number is required.");
        }

        var profiles = NormalizeProfiles(profileCodes);

        var aggregate = new ContractorWorkerAggregate();
        aggregate.ApplyChange(new WorkerRegisteredEvent
        {
            WorkerId = workerId,
            TenantId = SlugNormalizer.Normalize(tenantId),
            ContractorOrgId = SlugNormalizer.Normalize(contractorOrgId),
            FullName = fullName.Trim(),
            DocumentNumber = documentNumber.Trim(),
            AssignedProfileCodes = profiles,
            PhotoStorageKey = string.IsNullOrWhiteSpace(photoStorageKey) ? null : photoStorageKey.Trim(),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
        return aggregate;
    }

    public void AssignProfiles(IEnumerable<string> profileCodes, TenantActorContext actor, DateTimeOffset? timestampUtc = null)
    {
        if (Status == SubjectStatus.Revoked)
        {
            throw DomainError.Named("worker-revoked", "Cannot update profiles on a revoked worker.");
        }

        ApplyChange(new WorkerProfilesAssignedEvent
        {
            WorkerId = _id,
            TenantId = TenantId,
            AssignedProfileCodes = NormalizeProfiles(profileCodes),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    public void ChangeStatus(SubjectStatus status, string reason, TenantActorContext actor, DateTimeOffset? timestampUtc = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw DomainError.Named("empty-reason", "A reason is required when changing worker status.");
        }

        if (Status == status)
        {
            return;
        }

        var nextBadgeVersion = status != SubjectStatus.Active ? BadgeVersion + 1 : BadgeVersion;
        ApplyChange(new WorkerStatusChangedEvent
        {
            WorkerId = _id,
            TenantId = TenantId,
            Status = status,
            Reason = reason.Trim(),
            BadgeVersion = nextBadgeVersion,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    public void GrantTemporaryWaiver(
        string ruleCode,
        DateTimeOffset expiresAtUtc,
        string justification,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (Status != SubjectStatus.Active)
        {
            throw DomainError.Named("worker-not-active", "Temporary waivers can only be granted to active workers.");
        }

        if (string.IsNullOrWhiteSpace(ruleCode))
        {
            throw DomainError.Named("empty-rule-code", "Rule code is required for a temporary waiver.");
        }

        if (string.IsNullOrWhiteSpace(justification))
        {
            throw DomainError.Named("empty-justification", "Written justification is mandatory for a temporary waiver.");
        }

        var now = timestampUtc ?? DateTimeOffset.UtcNow;
        var duration = expiresAtUtc - now;
        if (duration <= TimeSpan.Zero || duration > MaxWaiverDuration)
        {
            throw DomainError.Named(
                "invalid-waiver-duration",
                "Temporary waivers must expire between now and {0} hours in the future.",
                (int)MaxWaiverDuration.TotalHours);
        }

        ApplyChange(new WorkerWaiverGrantedEvent
        {
            WorkerId = _id,
            TenantId = TenantId,
            RuleCode = ruleCode.Trim().ToUpperInvariant(),
            ExpiresAtUtc = expiresAtUtc,
            Justification = justification.Trim(),
            OccurredAtUtc = now,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    public void AcknowledgePolicy(
        Guid policyDocumentId,
        int policyVersion,
        string policyTitle,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (Status == SubjectStatus.Revoked)
        {
            throw DomainError.Named("worker-revoked", "Revoked workers cannot acknowledge safety policies.");
        }

        if (policyDocumentId == Guid.Empty)
        {
            throw DomainError.Named("empty-policy-id", "Policy document ID cannot be empty.");
        }

        if (policyVersion < 0)
        {
            throw DomainError.Named("invalid-policy-version", "Policy version must be non-negative.");
        }

        if (string.IsNullOrWhiteSpace(policyTitle))
        {
            throw DomainError.Named("empty-policy-title", "Policy title is required.");
        }

        ApplyChange(new WorkerPolicyAcknowledgedEvent
        {
            WorkerId = _id,
            TenantId = TenantId,
            PolicyDocumentId = policyDocumentId,
            PolicyVersion = policyVersion,
            PolicyTitle = policyTitle.Trim(),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    private static List<string> NormalizeProfiles(IEnumerable<string> codes) =>
        codes
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => SlugNormalizer.Normalize(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void Apply(WorkerRegisteredEvent e)
    {
        _id = e.WorkerId;
        TenantId = e.TenantId;
        ContractorOrgId = e.ContractorOrgId;
        FullName = e.FullName;
        DocumentNumber = e.DocumentNumber;
        PhotoStorageKey = e.PhotoStorageKey;
        Status = SubjectStatus.Active;
        BadgeVersion = 1;
        _profileCodes.Clear();
        foreach (var code in e.AssignedProfileCodes)
        {
            _profileCodes.Add(code);
        }
    }

    private void Apply(WorkerProfilesAssignedEvent e)
    {
        _profileCodes.Clear();
        foreach (var code in e.AssignedProfileCodes)
        {
            _profileCodes.Add(code);
        }
    }

    private void Apply(WorkerStatusChangedEvent e)
    {
        Status = e.Status;
        BadgeVersion = e.BadgeVersion;
    }

    private void Apply(WorkerWaiverGrantedEvent e)
    {
        _waivers[e.RuleCode] = new TemporaryWaiver(
            e.RuleCode,
            e.ExpiresAtUtc,
            e.Justification,
            e.ActorId,
            e.ActorDisplayName,
            e.OccurredAtUtc);
    }

    private void Apply(WorkerPolicyAcknowledgedEvent e)
    {
        _policyAcknowledgements[e.PolicyDocumentId] = new PolicyAcknowledgement(
            e.PolicyDocumentId,
            e.PolicyVersion,
            e.PolicyTitle,
            e.ActorId,
            e.ActorDisplayName,
            e.OccurredAtUtc);
    }
}
