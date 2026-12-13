using Documenta.Infrastructure.Normalization;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.GatePass;

public sealed class EquipmentAssetAggregate : AggregateRoot
{
    private Guid _id;
    private readonly HashSet<string> _profileCodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TemporaryWaiver> _waivers = new(StringComparer.OrdinalIgnoreCase);

    public override Guid Id => _id;
    public string TenantId { get; private set; } = string.Empty;
    public string ContractorOrgId { get; private set; } = string.Empty;
    public string AssetCategory { get; private set; } = string.Empty;
    public string SerialNumber { get; private set; } = string.Empty;
    public string Label { get; private set; } = string.Empty;
    public EquipmentStatus Status { get; private set; } = EquipmentStatus.Operational;
    public int BadgeVersion { get; private set; } = 1;
    public IReadOnlyCollection<string> AssignedProfileCodes => _profileCodes;
    public IReadOnlyCollection<TemporaryWaiver> Waivers => _waivers.Values;

    public EquipmentAssetAggregate()
    {
    }

    public static EquipmentAssetAggregate Register(
        Guid equipmentId,
        string tenantId,
        string contractorOrgId,
        string assetCategory,
        string serialNumber,
        string label,
        IEnumerable<string> profileCodes,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (equipmentId == Guid.Empty)
        {
            throw DomainError.Named("empty-id", "Equipment ID cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(contractorOrgId))
        {
            throw DomainError.Named("empty-contractor-org-id", "Contractor organization ID is required.");
        }

        if (string.IsNullOrWhiteSpace(assetCategory))
        {
            throw DomainError.Named("empty-asset-category", "Equipment category is required (e.g. 'Automated Ladder').");
        }

        if (string.IsNullOrWhiteSpace(serialNumber))
        {
            throw DomainError.Named("empty-serial-number", "Equipment serial number is required.");
        }

        var normalizedProfiles = NormalizeProfiles(profileCodes);
        var aggregate = new EquipmentAssetAggregate();
        aggregate.ApplyChange(new EquipmentRegisteredEvent
        {
            EquipmentId = equipmentId,
            TenantId = SlugNormalizer.Normalize(tenantId),
            ContractorOrgId = SlugNormalizer.Normalize(contractorOrgId),
            AssetCategory = assetCategory.Trim(),
            SerialNumber = serialNumber.Trim(),
            Label = string.IsNullOrWhiteSpace(label) ? $"{assetCategory.Trim()} ({serialNumber.Trim()})" : label.Trim(),
            AssignedProfileCodes = normalizedProfiles,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
        return aggregate;
    }

    public void AssignProfiles(IEnumerable<string> profileCodes, TenantActorContext actor, DateTimeOffset? timestampUtc = null)
    {
        if (Status == EquipmentStatus.Revoked)
        {
            throw DomainError.Named("equipment-revoked", "Cannot update profiles on revoked equipment.");
        }

        ApplyChange(new EquipmentProfilesAssignedEvent
        {
            EquipmentId = _id,
            TenantId = TenantId,
            AssignedProfileCodes = NormalizeProfiles(profileCodes),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    public void ChangeStatus(EquipmentStatus status, string reason, TenantActorContext actor, DateTimeOffset? timestampUtc = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw DomainError.Named("empty-reason", "A reason is required when changing equipment status.");
        }

        if (Status == status)
        {
            return;
        }

        var nextBadgeVersion = status != EquipmentStatus.Operational ? BadgeVersion + 1 : BadgeVersion;
        ApplyChange(new EquipmentStatusChangedEvent
        {
            EquipmentId = _id,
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
        if (Status != EquipmentStatus.Operational)
        {
            throw DomainError.Named("equipment-not-operational", "Temporary waivers can only be granted to operational equipment.");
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
        if (duration <= TimeSpan.Zero || duration > ContractorWorkerAggregate.MaxWaiverDuration)
        {
            throw DomainError.Named(
                "invalid-waiver-duration",
                "Temporary waivers must expire between now and {0} hours in the future.",
                (int)ContractorWorkerAggregate.MaxWaiverDuration.TotalHours);
        }

        ApplyChange(new EquipmentWaiverGrantedEvent
        {
            EquipmentId = _id,
            TenantId = TenantId,
            RuleCode = ruleCode.Trim().ToUpperInvariant(),
            ExpiresAtUtc = expiresAtUtc,
            Justification = justification.Trim(),
            OccurredAtUtc = now,
            ActorId = actor.ActorId,
            ActorDisplayName = actor.DisplayName
        });
    }

    public void RecordPreUseCheck(
        Guid checkId,
        IReadOnlyList<ChecklistItemAnswer> items,
        TenantActorContext actor,
        DateTimeOffset? timestampUtc = null)
    {
        if (Status == EquipmentStatus.Revoked)
        {
            throw DomainError.Named("equipment-revoked", "Cannot record a pre-use checklist on revoked equipment.");
        }

        if (items is null || items.Count == 0)
        {
            throw DomainError.Named("empty-checklist", "At least one pre-use checklist item is required.");
        }

        var normalized = items
            .Select(i => new ChecklistItemAnswer(
                string.IsNullOrWhiteSpace(i.Code) ? "ITEM" : i.Code.Trim().ToUpperInvariant(),
                string.IsNullOrWhiteSpace(i.Label) ? i.Code : i.Label.Trim(),
                i.Passed,
                i.IsCritical,
                string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes.Trim()))
            .ToList();

        var criticalFailure = normalized.Any(i => i.IsCritical && !i.Passed);
        var allPassed = normalized.All(i => i.Passed);
        var resultingStatus = criticalFailure ? EquipmentStatus.MaintenanceHold : Status;
        var nextBadgeVersion = criticalFailure && Status == EquipmentStatus.Operational
            ? BadgeVersion + 1
            : BadgeVersion;

        ApplyChange(new EquipmentPreUseCheckRecordedEvent
        {
            CheckId = checkId == Guid.Empty ? Guid.NewGuid() : checkId,
            EquipmentId = _id,
            TenantId = TenantId,
            ContractorOrgId = ContractorOrgId,
            AllPassed = allPassed,
            CriticalFailureDetected = criticalFailure,
            ResultingStatus = resultingStatus,
            BadgeVersion = nextBadgeVersion,
            Items = normalized,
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

    private void Apply(EquipmentRegisteredEvent e)
    {
        _id = e.EquipmentId;
        TenantId = e.TenantId;
        ContractorOrgId = e.ContractorOrgId;
        AssetCategory = e.AssetCategory;
        SerialNumber = e.SerialNumber;
        Label = e.Label;
        Status = EquipmentStatus.Operational;
        BadgeVersion = 1;
        _profileCodes.Clear();
        foreach (var code in e.AssignedProfileCodes)
        {
            _profileCodes.Add(code);
        }
    }

    private void Apply(EquipmentProfilesAssignedEvent e)
    {
        _profileCodes.Clear();
        foreach (var code in e.AssignedProfileCodes)
        {
            _profileCodes.Add(code);
        }
    }

    private void Apply(EquipmentStatusChangedEvent e)
    {
        Status = e.Status;
        BadgeVersion = e.BadgeVersion;
    }

    private void Apply(EquipmentWaiverGrantedEvent e)
    {
        _waivers[e.RuleCode] = new TemporaryWaiver(
            e.RuleCode,
            e.ExpiresAtUtc,
            e.Justification,
            e.ActorId,
            e.ActorDisplayName,
            e.OccurredAtUtc);
    }

    private void Apply(EquipmentPreUseCheckRecordedEvent e)
    {
        Status = e.ResultingStatus;
        BadgeVersion = e.BadgeVersion;
    }
}
