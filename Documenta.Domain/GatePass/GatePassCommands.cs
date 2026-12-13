using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;

namespace Documenta.Domain.GatePass;

// --- Compliance Profiles ---
public sealed class CreateComplianceProfileCommand(
    Guid profileId,
    string tenantId,
    string code,
    string name,
    string description,
    TenantActorContext actor) : Command
{
    public Guid ProfileId { get; } = profileId;
    public string TenantId { get; } = tenantId;
    public string Code { get; } = code;
    public string Name { get; } = name;
    public string Description { get; } = description;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class AddComplianceRuleCommand(
    Guid profileId,
    string tenantId,
    int expectedVersion,
    string ruleCode,
    string displayName,
    RuleSubjectScope appliesTo,
    bool requiresExpiryDate,
    int warningDaysBeforeExpiry,
    bool mandatory,
    TenantActorContext actor,
    RulePeriodicity periodicity = RulePeriodicity.FixedOrAnnual,
    int dueDayOfMonth = 15,
    int graceDays = 5) : Command
{
    public Guid ProfileId { get; } = profileId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public string RuleCode { get; } = ruleCode;
    public string DisplayName { get; } = displayName;
    public RuleSubjectScope AppliesTo { get; } = appliesTo;
    public bool RequiresExpiryDate { get; } = requiresExpiryDate;
    public int WarningDaysBeforeExpiry { get; } = warningDaysBeforeExpiry;
    public bool Mandatory { get; } = mandatory;
    public TenantActorContext Actor { get; } = actor;
    public RulePeriodicity Periodicity { get; } = periodicity;
    public int DueDayOfMonth { get; } = dueDayOfMonth;
    public int GraceDays { get; } = graceDays;
}

public sealed class RemoveComplianceRuleCommand(
    Guid profileId,
    string tenantId,
    int expectedVersion,
    string ruleCode,
    TenantActorContext actor) : Command
{
    public Guid ProfileId { get; } = profileId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public string RuleCode { get; } = ruleCode;
    public TenantActorContext Actor { get; } = actor;
}

// --- Contractor Organizations & Solo Contractors ---
public sealed class RegisterContractorOrgCommand(
    Guid contractorOrgAggregateId,
    string tenantId,
    string contractorOrgId,
    string name,
    string taxId,
    bool isIndependent,
    IReadOnlyList<string> allowedSiteIds,
    DateTimeOffset? contractStartUtc,
    DateTimeOffset? contractEndUtc,
    TenantActorContext actor) : Command
{
    public Guid ContractorOrgAggregateId { get; } = contractorOrgAggregateId;
    public string TenantId { get; } = tenantId;
    public string ContractorOrgId { get; } = contractorOrgId;
    public string Name { get; } = name;
    public string TaxId { get; } = taxId;
    public bool IsIndependent { get; } = isIndependent;
    public IReadOnlyList<string> AllowedSiteIds { get; } = allowedSiteIds;
    public DateTimeOffset? ContractStartUtc { get; } = contractStartUtc;
    public DateTimeOffset? ContractEndUtc { get; } = contractEndUtc;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class RegisterSoloContractorCommand(
    Guid contractorOrgAggregateId,
    Guid workerId,
    string tenantId,
    string contractorOrgId,
    string fullName,
    string taxId,
    string documentNumber,
    IReadOnlyList<string> allowedSiteIds,
    IReadOnlyList<string> assignedProfileCodes,
    DateTimeOffset? contractStartUtc,
    DateTimeOffset? contractEndUtc,
    string? photoStorageKey,
    TenantActorContext actor) : Command
{
    public Guid ContractorOrgAggregateId { get; } = contractorOrgAggregateId;
    public Guid WorkerId { get; } = workerId;
    public string TenantId { get; } = tenantId;
    public string ContractorOrgId { get; } = contractorOrgId;
    public string FullName { get; } = fullName;
    public string TaxId { get; } = taxId;
    public string DocumentNumber { get; } = documentNumber;
    public IReadOnlyList<string> AllowedSiteIds { get; } = allowedSiteIds;
    public IReadOnlyList<string> AssignedProfileCodes { get; } = assignedProfileCodes;
    public DateTimeOffset? ContractStartUtc { get; } = contractStartUtc;
    public DateTimeOffset? ContractEndUtc { get; } = contractEndUtc;
    public string? PhotoStorageKey { get; } = photoStorageKey;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class ChangeContractorOrgStatusCommand(
    Guid contractorOrgAggregateId,
    string tenantId,
    int expectedVersion,
    SubjectStatus status,
    string reason,
    TenantActorContext actor) : Command
{
    public Guid ContractorOrgAggregateId { get; } = contractorOrgAggregateId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public SubjectStatus Status { get; } = status;
    public string Reason { get; } = reason;
    public TenantActorContext Actor { get; } = actor;
}

// --- Workers ---
public sealed class RegisterWorkerCommand(
    Guid workerId,
    string tenantId,
    string contractorOrgId,
    string fullName,
    string documentNumber,
    IReadOnlyList<string> assignedProfileCodes,
    string? photoStorageKey,
    TenantActorContext actor) : Command
{
    public Guid WorkerId { get; } = workerId;
    public string TenantId { get; } = tenantId;
    public string ContractorOrgId { get; } = contractorOrgId;
    public string FullName { get; } = fullName;
    public string DocumentNumber { get; } = documentNumber;
    public IReadOnlyList<string> AssignedProfileCodes { get; } = assignedProfileCodes;
    public string? PhotoStorageKey { get; } = photoStorageKey;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class ChangeWorkerStatusCommand(
    Guid workerId,
    string tenantId,
    int expectedVersion,
    SubjectStatus status,
    string reason,
    TenantActorContext actor) : Command
{
    public Guid WorkerId { get; } = workerId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public SubjectStatus Status { get; } = status;
    public string Reason { get; } = reason;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class GrantWorkerWaiverCommand(
    Guid workerId,
    string tenantId,
    int expectedVersion,
    string ruleCode,
    DateTimeOffset expiresAtUtc,
    string justification,
    TenantActorContext actor) : Command
{
    public Guid WorkerId { get; } = workerId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public string RuleCode { get; } = ruleCode;
    public DateTimeOffset ExpiresAtUtc { get; } = expiresAtUtc;
    public string Justification { get; } = justification;
    public TenantActorContext Actor { get; } = actor;
}

// --- Equipment Assets ---
public sealed class RegisterEquipmentCommand(
    Guid equipmentId,
    string tenantId,
    string contractorOrgId,
    string assetCategory,
    string serialNumber,
    string label,
    IReadOnlyList<string> assignedProfileCodes,
    TenantActorContext actor) : Command
{
    public Guid EquipmentId { get; } = equipmentId;
    public string TenantId { get; } = tenantId;
    public string ContractorOrgId { get; } = contractorOrgId;
    public string AssetCategory { get; } = assetCategory;
    public string SerialNumber { get; } = serialNumber;
    public string Label { get; } = label;
    public IReadOnlyList<string> AssignedProfileCodes { get; } = assignedProfileCodes;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class ChangeEquipmentStatusCommand(
    Guid equipmentId,
    string tenantId,
    int expectedVersion,
    EquipmentStatus status,
    string reason,
    TenantActorContext actor) : Command
{
    public Guid EquipmentId { get; } = equipmentId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public EquipmentStatus Status { get; } = status;
    public string Reason { get; } = reason;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class GrantEquipmentWaiverCommand(
    Guid equipmentId,
    string tenantId,
    int expectedVersion,
    string ruleCode,
    DateTimeOffset expiresAtUtc,
    string justification,
    TenantActorContext actor) : Command
{
    public Guid EquipmentId { get; } = equipmentId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public string RuleCode { get; } = ruleCode;
    public DateTimeOffset ExpiresAtUtc { get; } = expiresAtUtc;
    public string Justification { get; } = justification;
    public TenantActorContext Actor { get; } = actor;
}

// --- Compliance Credentials ---
public sealed class SubmitCredentialCommand(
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
    string? billingPeriod = null) : Command
{
    public Guid CredentialId { get; } = credentialId;
    public string TenantId { get; } = tenantId;
    public string ContractorOrgId { get; } = contractorOrgId;
    public RuleSubjectScope SubjectScope { get; } = subjectScope;
    public string SubjectId { get; } = subjectId;
    public string RuleCode { get; } = ruleCode;
    public string StorageKey { get; } = storageKey;
    public string Sha256Hex { get; } = sha256Hex;
    public string FileName { get; } = fileName;
    public string ContentType { get; } = contentType;
    public string? PolicyNumber { get; } = policyNumber;
    public DateTimeOffset IssuedAtUtc { get; } = issuedAtUtc;
    public DateTimeOffset? ExpiresAtUtc { get; } = expiresAtUtc;
    public TenantActorContext Actor { get; } = actor;
    public string? BillingPeriod { get; } = billingPeriod;
}

public sealed class ApproveCredentialCommand(
    Guid credentialId,
    string tenantId,
    int expectedVersion,
    DateTimeOffset? verifiedExpiresAtUtc,
    string? notes,
    TenantActorContext actor) : Command
{
    public Guid CredentialId { get; } = credentialId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public DateTimeOffset? VerifiedExpiresAtUtc { get; } = verifiedExpiresAtUtc;
    public string? Notes { get; } = notes;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class RejectCredentialCommand(
    Guid credentialId,
    string tenantId,
    int expectedVersion,
    string reason,
    TenantActorContext actor) : Command
{
    public Guid CredentialId { get; } = credentialId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public string Reason { get; } = reason;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class RevokeCredentialCommand(
    Guid credentialId,
    string tenantId,
    int expectedVersion,
    string reason,
    TenantActorContext actor) : Command
{
    public Guid CredentialId { get; } = credentialId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public string Reason { get; } = reason;
    public TenantActorContext Actor { get; } = actor;
}

// --- Gate Checks ---
public sealed class RecordGateCheckCommand(
    Guid gateCheckAggregateId,
    Guid scanId,
    string tenantId,
    string siteId,
    string gateId,
    GateDirection direction,
    RuleSubjectScope? subjectScope,
    string subjectId,
    string subjectLabel,
    string contractorOrgId,
    string? photoStorageKey,
    int badgeVersion,
    bool signatureValid,
    string outcome,
    bool isOfflineSync,
    string? offlineOutcome,
    bool hasDiscrepancy,
    IReadOnlyList<string> discrepancyReasons,
    IReadOnlyList<ClearanceDeficiency> deficiencies,
    IReadOnlyList<ClearanceWarning> warnings,
    DateTimeOffset? validUntilUtc,
    DateTimeOffset checkedAtUtc,
    DateTimeOffset? syncedAtUtc,
    TenantActorContext actor) : Command
{
    public Guid GateCheckAggregateId { get; } = gateCheckAggregateId;
    public Guid ScanId { get; } = scanId;
    public string TenantId { get; } = tenantId;
    public string SiteId { get; } = siteId;
    public string GateId { get; } = gateId;
    public GateDirection Direction { get; } = direction;
    public RuleSubjectScope? SubjectScope { get; } = subjectScope;
    public string SubjectId { get; } = subjectId;
    public string SubjectLabel { get; } = subjectLabel;
    public string ContractorOrgId { get; } = contractorOrgId;
    public string? PhotoStorageKey { get; } = photoStorageKey;
    public int BadgeVersion { get; } = badgeVersion;
    public bool SignatureValid { get; } = signatureValid;
    public string Outcome { get; } = outcome;
    public bool IsOfflineSync { get; } = isOfflineSync;
    public string? OfflineOutcome { get; } = offlineOutcome;
    public bool HasDiscrepancy { get; } = hasDiscrepancy;
    public IReadOnlyList<string> DiscrepancyReasons { get; } = discrepancyReasons;
    public IReadOnlyList<ClearanceDeficiency> Deficiencies { get; } = deficiencies;
    public IReadOnlyList<ClearanceWarning> Warnings { get; } = warnings;
    public DateTimeOffset? ValidUntilUtc { get; } = validUntilUtc;
    public DateTimeOffset CheckedAtUtc { get; } = checkedAtUtc;
    public DateTimeOffset? SyncedAtUtc { get; } = syncedAtUtc;
    public TenantActorContext Actor { get; } = actor;
}

// --- Policy Read-Acknowledgement & Equipment Pre-Use Safety Checklists (Phase 7) ---
public sealed class AcknowledgeWorkerPolicyCommand(
    Guid workerId,
    string tenantId,
    int expectedVersion,
    Guid policyDocumentId,
    int policyVersion,
    string policyTitle,
    TenantActorContext actor) : Command
{
    public Guid WorkerId { get; } = workerId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public Guid PolicyDocumentId { get; } = policyDocumentId;
    public int PolicyVersion { get; } = policyVersion;
    public string PolicyTitle { get; } = policyTitle;
    public TenantActorContext Actor { get; } = actor;
}

public sealed class RecordEquipmentPreUseCheckCommand(
    Guid checkId,
    Guid equipmentId,
    string tenantId,
    int expectedVersion,
    IReadOnlyList<ChecklistItemAnswer> items,
    TenantActorContext actor) : Command
{
    public Guid CheckId { get; } = checkId;
    public Guid EquipmentId { get; } = equipmentId;
    public string TenantId { get; } = tenantId;
    public int ExpectedVersion { get; } = expectedVersion;
    public IReadOnlyList<ChecklistItemAnswer> Items { get; } = items;
    public TenantActorContext Actor { get; } = actor;
}
