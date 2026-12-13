using Documenta.Infrastructure.Storage;

namespace Documenta.Domain.GatePass;


public sealed record ComplianceProfileView(
    Guid Id,
    string TenantId,
    string Code,
    string Name,
    string Description,
    IReadOnlyList<ComplianceRuleDefinition> Rules,
    int Version,
    DateTimeOffset UpdatedAtUtc);

public sealed record ContractorOrgView(
    Guid Id,
    string TenantId,
    string ContractorOrgId,
    string Name,
    string TaxId,
    bool IsIndependent,
    SubjectStatus Status,
    IReadOnlyList<string> AllowedSiteIds,
    DateTimeOffset? ContractStartUtc,
    DateTimeOffset? ContractEndUtc,
    int Version,
    DateTimeOffset UpdatedAtUtc);

public sealed record WorkerView(
    Guid Id,
    string TenantId,
    string ContractorOrgId,
    string FullName,
    string DocumentNumber,
    string? PhotoStorageKey,
    SubjectStatus Status,
    int BadgeVersion,
    IReadOnlyList<string> AssignedProfileCodes,
    IReadOnlyList<TemporaryWaiver> Waivers,
    int Version,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<PolicyAcknowledgement>? PolicyAcknowledgements = null);

public sealed record EquipmentView(
    Guid Id,
    string TenantId,
    string ContractorOrgId,
    string AssetCategory,
    string SerialNumber,
    string Label,
    EquipmentStatus Status,
    int BadgeVersion,
    IReadOnlyList<string> AssignedProfileCodes,
    IReadOnlyList<TemporaryWaiver> Waivers,
    int Version,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? LastPreUseCheckUtc = null,
    bool? LastPreUseCheckPassed = null);

public sealed record ComplianceCredentialView(
    Guid Id,
    string TenantId,
    string ContractorOrgId,
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string RuleCode,
    string StorageKey,
    string Sha256Hex,
    string FileName,
    string ContentType,
    string? PolicyNumber,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    CredentialStatus Status,
    string SubmittedByActorId,
    string SubmittedByDisplayName,
    string? ReviewedByDisplayName,
    string? ReviewNotes,
    int Version,
    DateTimeOffset UpdatedAtUtc,
    string? BillingPeriod = null);

public sealed record GatePassTenantSummary(
    string TenantId,
    int ProfilesCount,
    int ContractorOrgsCount,
    int SoloContractorsCount,
    int WorkersCount,
    int EquipmentCount,
    int PendingReviewsCount,
    int ApprovedCredentialsCount);

public sealed record GateLogEntryView(
    Guid ScanId,
    Guid GateAggregateId,
    int ChainVersion,
    string TenantId,
    string SiteId,
    string GateId,
    GateDirection Direction,
    RuleSubjectScope? SubjectScope,
    string SubjectId,
    string SubjectLabel,
    string ContractorOrgId,
    string? PhotoStorageKey,
    int BadgeVersion,
    bool SignatureValid,
    string Outcome,
    bool IsOfflineSync,
    string? OfflineOutcome,
    bool HasDiscrepancy,
    IReadOnlyList<string> DiscrepancyReasons,
    IReadOnlyList<ClearanceDeficiency> Deficiencies,
    IReadOnlyList<ClearanceWarning> Warnings,
    string CheckedByActorId,
    string CheckedByDisplayName,
    DateTimeOffset CheckedAtUtc,
    DateTimeOffset? SyncedAtUtc);

public sealed record MusterEntryView(
    string TenantId,
    string SiteId,
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string SubjectLabel,
    string ContractorOrgId,
    string? PhotoStorageKey,
    int BadgeVersion,
    Guid EntryScanId,
    string EntryGateId,
    DateTimeOffset CheckedInAtUtc,
    bool HasDiscrepancy,
    IReadOnlyList<string> DiscrepancyReasons);

public sealed record MusterListResponse(
    string TenantId,
    string? SiteId,
    int TotalOnSite,
    int WorkersOnSite,
    int EquipmentOnSite,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<MusterEntryView> Entries);

public sealed record GateLogsResponse(
    string TenantId,
    string? SiteId,
    bool ChainIntegrityValid,
    int TotalLogsReturned,
    IReadOnlyList<CompromisedEventRecord> CompromisedGateEvents,
    IReadOnlyList<GateLogEntryView> Logs);

public sealed record GateSubjectBadgeStatus(
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string ContractorOrgId,
    int BadgeVersion,
    string SubjectStatus,
    string OrgStatus,
    bool IsRevokedOrInactive,
    DateTimeOffset UpdatedAtUtc);

public sealed record GateRevocationsResponse(
    string TenantId,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<GateSubjectBadgeStatus> RevokedOrInactive,
    IReadOnlyList<GateSubjectBadgeStatus> AllSubjects);

public interface IGatePassReadStore
{
    event Action? Changed;

    Task ApplyEventAsync(GatePassEvent @event, CancellationToken cancellationToken = default);
    Task ResetAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ComplianceProfileView>> GetProfilesAsync(string tenantId, CancellationToken cancellationToken = default);
    Task<ComplianceProfileView?> GetProfileByIdAsync(string tenantId, Guid profileId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ContractorOrgView>> GetContractorOrgsAsync(string tenantId, CancellationToken cancellationToken = default);
    Task<ContractorOrgView?> GetContractorOrgAsync(string tenantId, string contractorOrgId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkerView>> GetWorkersAsync(string tenantId, string? contractorOrgId = null, CancellationToken cancellationToken = default);
    Task<WorkerView?> GetWorkerByIdAsync(string tenantId, Guid workerId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EquipmentView>> GetEquipmentAsync(string tenantId, string? contractorOrgId = null, CancellationToken cancellationToken = default);
    Task<EquipmentView?> GetEquipmentByIdAsync(string tenantId, Guid equipmentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsAsync(
        string tenantId,
        string? contractorOrgId = null,
        CredentialStatus? status = null,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsForSubjectAsync(
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope subjectScope,
        string subjectId,
        CancellationToken cancellationToken = default);
    Task<ComplianceCredentialView?> GetCredentialByIdAsync(string tenantId, Guid credentialId, CancellationToken cancellationToken = default);

    Task<GatePassTenantSummary> GetSummaryAsync(string tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GateLogEntryView>> GetGateLogsAsync(
        string tenantId,
        string? siteId = null,
        GateDirection? direction = null,
        RuleSubjectScope? subjectScope = null,
        string? subjectId = null,
        int limit = 200,
        CancellationToken cancellationToken = default);

    Task<GateLogEntryView?> GetGateLogByScanIdAsync(
        string tenantId,
        Guid scanId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MusterEntryView>> GetMusterEntriesAsync(
        string tenantId,
        string? siteId = null,
        RuleSubjectScope? subjectScope = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EquipmentPreUseCheckView>> GetEquipmentPreUseChecksAsync(
        string tenantId,
        Guid equipmentId,
        int limit = 50,
        CancellationToken cancellationToken = default);
}

