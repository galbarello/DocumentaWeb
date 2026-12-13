using Documenta.Infrastructure;

namespace Documenta.Domain.GatePass;

public abstract class GatePassEvent : Event
{
    public string TenantId { get; init; } = string.Empty;
    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public string ActorId { get; init; } = "system";
    public string ActorDisplayName { get; init; } = "System";
}

// --- Compliance Profile Events ---
public sealed class ComplianceProfileCreatedEvent : GatePassEvent
{
    public Guid ProfileId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    public override string ToString() => $"Created compliance profile '{Code}' ({Name})";
}

public sealed class ComplianceRuleAddedEvent : GatePassEvent
{
    public Guid ProfileId { get; init; }
    public string RuleCode { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public RuleSubjectScope AppliesTo { get; init; }
    public bool RequiresExpiryDate { get; init; } = true;
    public int WarningDaysBeforeExpiry { get; init; } = 15;
    public bool Mandatory { get; init; } = true;
    public RulePeriodicity Periodicity { get; init; } = RulePeriodicity.FixedOrAnnual;
    public int DueDayOfMonth { get; init; } = 15;
    public int GraceDays { get; init; } = 5;

    public override string ToString() => $"Added rule '{RuleCode}' ({AppliesTo}) to profile";
}

public sealed class ComplianceRuleRemovedEvent : GatePassEvent
{
    public Guid ProfileId { get; init; }
    public string RuleCode { get; init; } = string.Empty;

    public override string ToString() => $"Removed rule '{RuleCode}' from profile";
}

// --- Contractor Organization Events ---
public sealed class ContractorOrgRegisteredEvent : GatePassEvent
{
    public Guid ContractorOrgAggregateId { get; init; }
    public string ContractorOrgId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string TaxId { get; init; } = string.Empty;
    public bool IsIndependent { get; init; }
    public IReadOnlyList<string> AllowedSiteIds { get; init; } = [];
    public DateTimeOffset? ContractStartUtc { get; init; }
    public DateTimeOffset? ContractEndUtc { get; init; }

    public override string ToString() =>
        IsIndependent
            ? $"Registered solo contractor '{Name}' ({ContractorOrgId})"
            : $"Registered contractor company '{Name}' ({ContractorOrgId})";
}

public sealed class ContractorOrgStatusChangedEvent : GatePassEvent
{
    public Guid ContractorOrgAggregateId { get; init; }
    public string ContractorOrgId { get; init; } = string.Empty;
    public SubjectStatus Status { get; init; }
    public string Reason { get; init; } = string.Empty;

    public override string ToString() => $"Changed contractor org '{ContractorOrgId}' status to {Status}";
}

// --- Contractor Worker Events ---
public sealed class WorkerRegisteredEvent : GatePassEvent
{
    public Guid WorkerId { get; init; }
    public string ContractorOrgId { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string DocumentNumber { get; init; } = string.Empty;
    public IReadOnlyList<string> AssignedProfileCodes { get; init; } = [];
    public string? PhotoStorageKey { get; init; }

    public override string ToString() => $"Registered worker '{FullName}' ({ContractorOrgId})";
}

public sealed class WorkerProfilesAssignedEvent : GatePassEvent
{
    public Guid WorkerId { get; init; }
    public IReadOnlyList<string> AssignedProfileCodes { get; init; } = [];

    public override string ToString() => $"Assigned profiles [{string.Join(", ", AssignedProfileCodes)}] to worker";
}

public sealed class WorkerStatusChangedEvent : GatePassEvent
{
    public Guid WorkerId { get; init; }
    public SubjectStatus Status { get; init; }
    public string Reason { get; init; } = string.Empty;
    public int BadgeVersion { get; init; }

    public override string ToString() => $"Changed worker status to {Status} (badge v{BadgeVersion})";
}

public sealed class WorkerWaiverGrantedEvent : GatePassEvent
{
    public Guid WorkerId { get; init; }
    public string RuleCode { get; init; } = string.Empty;
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public string Justification { get; init; } = string.Empty;

    public override string ToString() => $"Granted temporary waiver for rule '{RuleCode}' until {ExpiresAtUtc:u}";
}

// --- Equipment Asset Events ---
public sealed class EquipmentRegisteredEvent : GatePassEvent
{
    public Guid EquipmentId { get; init; }
    public string ContractorOrgId { get; init; } = string.Empty;
    public string AssetCategory { get; init; } = string.Empty;
    public string SerialNumber { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public IReadOnlyList<string> AssignedProfileCodes { get; init; } = [];

    public override string ToString() => $"Registered equipment '{Label}' ({AssetCategory}, SN: {SerialNumber})";
}

public sealed class EquipmentProfilesAssignedEvent : GatePassEvent
{
    public Guid EquipmentId { get; init; }
    public IReadOnlyList<string> AssignedProfileCodes { get; init; } = [];

    public override string ToString() => $"Assigned profiles [{string.Join(", ", AssignedProfileCodes)}] to equipment";
}

public sealed class EquipmentStatusChangedEvent : GatePassEvent
{
    public Guid EquipmentId { get; init; }
    public EquipmentStatus Status { get; init; }
    public string Reason { get; init; } = string.Empty;
    public int BadgeVersion { get; init; }

    public override string ToString() => $"Changed equipment status to {Status} (badge v{BadgeVersion})";
}

public sealed class EquipmentWaiverGrantedEvent : GatePassEvent
{
    public Guid EquipmentId { get; init; }
    public string RuleCode { get; init; } = string.Empty;
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public string Justification { get; init; } = string.Empty;

    public override string ToString() => $"Granted temporary equipment waiver for rule '{RuleCode}' until {ExpiresAtUtc:u}";
}

// --- Compliance Credential Events ---
public sealed class CredentialSubmittedEvent : GatePassEvent
{
    public Guid CredentialId { get; init; }
    public string ContractorOrgId { get; init; } = string.Empty;
    public RuleSubjectScope SubjectScope { get; init; }
    public string SubjectId { get; init; } = string.Empty;
    public string RuleCode { get; init; } = string.Empty;
    public string StorageKey { get; init; } = string.Empty;
    public string Sha256Hex { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string ContentType { get; init; } = string.Empty;
    public string? PolicyNumber { get; init; }
    public DateTimeOffset IssuedAtUtc { get; init; }
    public DateTimeOffset? ExpiresAtUtc { get; init; }
    public string? BillingPeriod { get; init; }

    public override string ToString() => $"Submitted credential '{RuleCode}' for {SubjectScope}:{SubjectId}";
}

public sealed class CredentialApprovedEvent : GatePassEvent
{
    public Guid CredentialId { get; init; }
    public DateTimeOffset? VerifiedExpiresAtUtc { get; init; }
    public string? Notes { get; init; }

    public override string ToString() => "Approved compliance credential";
}

public sealed class CredentialRejectedEvent : GatePassEvent
{
    public Guid CredentialId { get; init; }
    public string Reason { get; init; } = string.Empty;

    public override string ToString() => $"Rejected compliance credential: {Reason}";
}

public sealed class CredentialRevokedEvent : GatePassEvent
{
    public Guid CredentialId { get; init; }
    public string Reason { get; init; } = string.Empty;

    public override string ToString() => $"Revoked compliance credential: {Reason}";
}

// --- Gate Check Events ---
public sealed class GateAccessCheckedEvent : GatePassEvent
{
    public Guid GateCheckAggregateId { get; init; }
    public Guid ScanId { get; init; }
    public string SiteId { get; init; } = string.Empty;
    public string GateId { get; init; } = string.Empty;
    public GateDirection Direction { get; init; }
    public RuleSubjectScope? SubjectScope { get; init; }
    public string SubjectId { get; init; } = string.Empty;
    public string SubjectLabel { get; init; } = string.Empty;
    public string ContractorOrgId { get; init; } = string.Empty;
    public string? PhotoStorageKey { get; init; }
    public int BadgeVersion { get; init; }
    public bool SignatureValid { get; init; } = true;
    public string Outcome { get; init; } = "DENIED"; // "GRANTED" | "DENIED"
    public bool IsOfflineSync { get; init; }
    public string? OfflineOutcome { get; init; }
    public bool HasDiscrepancy { get; init; }
    public IReadOnlyList<string> DiscrepancyReasons { get; init; } = [];
    public IReadOnlyList<ClearanceDeficiency> Deficiencies { get; init; } = [];
    public IReadOnlyList<ClearanceWarning> Warnings { get; init; } = [];
    public DateTimeOffset? ValidUntilUtc { get; init; }
    public DateTimeOffset? SyncedAtUtc { get; init; }

    public override string ToString() =>
        $"Gate {Direction} {Outcome} for {SubjectScope?.ToString() ?? "Unknown"}:{SubjectId} at {SiteId}/{GateId} (scan {ScanId:N})";
}

// --- Policy Read-Acknowledgement & Equipment Pre-Use Safety Checklists (Phase 7) ---
public sealed record PolicyAcknowledgement(
    Guid PolicyDocumentId,
    int PolicyVersion,
    string PolicyTitle,
    string AcknowledgedByActorId,
    string AcknowledgedByDisplayName,
    DateTimeOffset AcknowledgedAtUtc);

public sealed class WorkerPolicyAcknowledgedEvent : GatePassEvent
{
    public Guid WorkerId { get; init; }
    public Guid PolicyDocumentId { get; init; }
    public int PolicyVersion { get; init; }
    public string PolicyTitle { get; init; } = string.Empty;

    public override string ToString() =>
        $"Worker acknowledged Host Policy '{PolicyTitle}' (v{PolicyVersion})";
}

public sealed record ChecklistItemAnswer(
    string Code,
    string Label,
    bool Passed,
    bool IsCritical,
    string? Notes = null);

public sealed record EquipmentPreUseCheckView(
    Guid CheckId,
    Guid EquipmentId,
    string TenantId,
    string ContractorOrgId,
    bool AllPassed,
    bool CriticalFailureDetected,
    EquipmentStatus ResultingStatus,
    IReadOnlyList<ChecklistItemAnswer> Items,
    string InspectedByActorId,
    string InspectedByDisplayName,
    DateTimeOffset InspectedAtUtc);

public sealed class EquipmentPreUseCheckRecordedEvent : GatePassEvent
{
    public Guid CheckId { get; init; }
    public Guid EquipmentId { get; init; }
    public string ContractorOrgId { get; init; } = string.Empty;
    public bool AllPassed { get; init; }
    public bool CriticalFailureDetected { get; init; }
    public EquipmentStatus ResultingStatus { get; init; }
    public int BadgeVersion { get; init; }
    public IReadOnlyList<ChecklistItemAnswer> Items { get; init; } = [];

    public override string ToString() =>
        CriticalFailureDetected
            ? $"Equipment pre-use checklist FAILED critically — placed on MaintenanceHold (badge v{BadgeVersion})"
            : AllPassed
                ? "Equipment pre-use checklist PASSED"
                : "Equipment pre-use checklist completed with non-critical observations";
}
