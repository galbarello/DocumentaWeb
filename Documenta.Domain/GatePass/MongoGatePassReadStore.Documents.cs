using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Documenta.Domain.GatePass;

public sealed partial class MongoGatePassReadStore
{
    private sealed class ProfileDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public List<RuleSubDoc> Rules { get; set; } = [];
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public ComplianceProfileView ToView() =>
            new(Id, TenantId, Code, Name, Description,
                Rules.Select(r => new ComplianceRuleDefinition(
                    r.RuleCode, r.DisplayName, r.AppliesTo, r.RequiresExpiryDate, r.WarningDaysBeforeExpiry, r.Mandatory,
                    r.Periodicity, r.DueDayOfMonth > 0 ? r.DueDayOfMonth : 15, r.GraceDays)).ToList(),
                Version, UpdatedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class RuleSubDoc
    {
        public string RuleCode { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public RuleSubjectScope AppliesTo { get; set; }
        public bool RequiresExpiryDate { get; set; }
        public int WarningDaysBeforeExpiry { get; set; }
        public bool Mandatory { get; set; }
        public RulePeriodicity Periodicity { get; set; } = RulePeriodicity.FixedOrAnnual;
        public int DueDayOfMonth { get; set; } = 15;
        public int GraceDays { get; set; } = 5;
    }

    private sealed class WaiverSubDoc
    {
        public string RuleCode { get; set; } = string.Empty;
        public DateTimeOffset ExpiresAtUtc { get; set; }
        public string Justification { get; set; } = string.Empty;
        public string GrantedByActorId { get; set; } = string.Empty;
        public string GrantedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset GrantedAtUtc { get; set; }

        public TemporaryWaiver ToModel() =>
            new(RuleCode, ExpiresAtUtc, Justification, GrantedByActorId, GrantedByDisplayName, GrantedAtUtc);
    }

    private sealed class ContractorOrgDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string TaxId { get; set; } = string.Empty;
        public bool IsIndependent { get; set; }
        public SubjectStatus Status { get; set; }
        public List<string> AllowedSiteIds { get; set; } = [];
        public DateTimeOffset? ContractStartUtc { get; set; }
        public DateTimeOffset? ContractEndUtc { get; set; }
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public ContractorOrgView ToView() =>
            new(Id, TenantId, ContractorOrgId, Name, TaxId, IsIndependent, Status,
                AllowedSiteIds, ContractStartUtc, ContractEndUtc, Version, UpdatedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class PolicyAckSubDoc
    {
        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid PolicyDocumentId { get; set; }
        public int PolicyVersion { get; set; }
        public string PolicyTitle { get; set; } = string.Empty;
        public string AcknowledgedByActorId { get; set; } = string.Empty;
        public string AcknowledgedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset AcknowledgedAtUtc { get; set; }

        public PolicyAcknowledgement ToModel() =>
            new(PolicyDocumentId, PolicyVersion, PolicyTitle, AcknowledgedByActorId, AcknowledgedByDisplayName, AcknowledgedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class WorkerDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string DocumentNumber { get; set; } = string.Empty;
        public string? PhotoStorageKey { get; set; }
        public SubjectStatus Status { get; set; }
        public int BadgeVersion { get; set; }
        public List<string> AssignedProfileCodes { get; set; } = [];
        public List<WaiverSubDoc> Waivers { get; set; } = [];
        public List<PolicyAckSubDoc> PolicyAcknowledgements { get; set; } = [];
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public WorkerView ToView() =>
            new(Id, TenantId, ContractorOrgId, FullName, DocumentNumber, PhotoStorageKey,
                Status, BadgeVersion, AssignedProfileCodes, Waivers.Select(w => w.ToModel()).ToList(),
                Version, UpdatedAtUtc, PolicyAcknowledgements.Select(a => a.ToModel()).ToList());
    }

    [BsonIgnoreExtraElements]
    private sealed class EquipmentDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string AssetCategory { get; set; } = string.Empty;
        public string SerialNumber { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public EquipmentStatus Status { get; set; }
        public int BadgeVersion { get; set; }
        public List<string> AssignedProfileCodes { get; set; } = [];
        public List<WaiverSubDoc> Waivers { get; set; } = [];
        public DateTimeOffset? LastPreUseCheckUtc { get; set; }
        public bool? LastPreUseCheckPassed { get; set; }
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public EquipmentView ToView() =>
            new(Id, TenantId, ContractorOrgId, AssetCategory, SerialNumber, Label,
                Status, BadgeVersion, AssignedProfileCodes, Waivers.Select(w => w.ToModel()).ToList(),
                Version, UpdatedAtUtc, LastPreUseCheckUtc, LastPreUseCheckPassed);
    }

    [BsonIgnoreExtraElements]
    private sealed class ChecklistItemSubDoc
    {
        public string Code { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public bool Passed { get; set; }
        public bool IsCritical { get; set; }
        public string? Notes { get; set; }

        public ChecklistItemAnswer ToModel() => new(Code, Label, Passed, IsCritical, Notes);
    }

    [BsonIgnoreExtraElements]
    private sealed class EquipmentCheckDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid CheckId { get; set; }
        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid EquipmentId { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public bool AllPassed { get; set; }
        public bool CriticalFailureDetected { get; set; }
        public EquipmentStatus ResultingStatus { get; set; }
        public List<ChecklistItemSubDoc> Items { get; set; } = [];
        public string InspectedByActorId { get; set; } = string.Empty;
        public string InspectedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset InspectedAtUtc { get; set; }

        public EquipmentPreUseCheckView ToView() =>
            new(CheckId, EquipmentId, TenantId, ContractorOrgId, AllPassed, CriticalFailureDetected, ResultingStatus,
                Items.Select(i => i.ToModel()).ToList(), InspectedByActorId, InspectedByDisplayName, InspectedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class CredentialDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public RuleSubjectScope SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string RuleCode { get; set; } = string.Empty;
        public string StorageKey { get; set; } = string.Empty;
        public string Sha256Hex { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = string.Empty;
        public string? PolicyNumber { get; set; }
        public DateTimeOffset IssuedAtUtc { get; set; }
        public DateTimeOffset? ExpiresAtUtc { get; set; }
        public string? BillingPeriod { get; set; }
        public CredentialStatus Status { get; set; }
        public string SubmittedByActorId { get; set; } = string.Empty;
        public string SubmittedByDisplayName { get; set; } = string.Empty;
        public string? ReviewedByDisplayName { get; set; }
        public string? ReviewNotes { get; set; }
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public ComplianceCredentialView ToView() =>
            new(Id, TenantId, ContractorOrgId, SubjectScope, SubjectId, RuleCode,
                StorageKey, Sha256Hex, FileName, ContentType, PolicyNumber,
                IssuedAtUtc, ExpiresAtUtc, Status, SubmittedByActorId, SubmittedByDisplayName,
                ReviewedByDisplayName, ReviewNotes, Version, UpdatedAtUtc, BillingPeriod);
    }

    [BsonIgnoreExtraElements]
    private sealed class DeficiencySubDoc
    {
        public string RuleCode { get; set; } = string.Empty;
        public string RuleName { get; set; } = string.Empty;
        public RuleSubjectScope Scope { get; set; }
        public string Reason { get; set; } = string.Empty;

        public ClearanceDeficiency ToModel() => new(RuleCode, RuleName, Scope, Reason);

        public static DeficiencySubDoc FromModel(ClearanceDeficiency d) =>
            new() { RuleCode = d.RuleCode, RuleName = d.RuleName, Scope = d.Scope, Reason = d.Reason };
    }

    [BsonIgnoreExtraElements]
    private sealed class WarningSubDoc
    {
        public string RuleCode { get; set; } = string.Empty;
        public string RuleName { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset? ExpiresAtUtc { get; set; }

        public ClearanceWarning ToModel() => new(RuleCode, RuleName, Message, ExpiresAtUtc);

        public static WarningSubDoc FromModel(ClearanceWarning w) =>
            new() { RuleCode = w.RuleCode, RuleName = w.RuleName, Message = w.Message, ExpiresAtUtc = w.ExpiresAtUtc };
    }

    [BsonIgnoreExtraElements]
    private sealed class GateLogDoc
    {
        [BsonId]
        public ObjectId Id { get; set; }

        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid ScanId { get; set; }

        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid GateAggregateId { get; set; }

        public int ChainVersion { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string SiteId { get; set; } = string.Empty;
        public string GateId { get; set; } = string.Empty;
        public GateDirection Direction { get; set; }
        public RuleSubjectScope? SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string SubjectLabel { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string? PhotoStorageKey { get; set; }
        public int BadgeVersion { get; set; }
        public bool SignatureValid { get; set; }
        public string Outcome { get; set; } = string.Empty;
        public bool IsOfflineSync { get; set; }
        public string? OfflineOutcome { get; set; }
        public bool HasDiscrepancy { get; set; }
        public List<string> DiscrepancyReasons { get; set; } = [];
        public List<DeficiencySubDoc> Deficiencies { get; set; } = [];
        public List<WarningSubDoc> Warnings { get; set; } = [];
        public string CheckedByActorId { get; set; } = string.Empty;
        public string CheckedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset CheckedAtUtc { get; set; }
        public DateTimeOffset? SyncedAtUtc { get; set; }

        public GateLogEntryView ToView() =>
            new(ScanId, GateAggregateId, ChainVersion, TenantId, SiteId, GateId, Direction,
                SubjectScope, SubjectId, SubjectLabel, ContractorOrgId, PhotoStorageKey,
                BadgeVersion, SignatureValid, Outcome, IsOfflineSync, OfflineOutcome,
                HasDiscrepancy, DiscrepancyReasons,
                Deficiencies.Select(d => d.ToModel()).ToList(),
                Warnings.Select(w => w.ToModel()).ToList(),
                CheckedByActorId, CheckedByDisplayName, CheckedAtUtc, SyncedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class MusterDoc
    {
        [BsonId]
        public ObjectId Id { get; set; }

        public string TenantId { get; set; } = string.Empty;
        public string SiteId { get; set; } = string.Empty;
        public RuleSubjectScope SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string SubjectLabel { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string? PhotoStorageKey { get; set; }
        public int BadgeVersion { get; set; }

        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid EntryScanId { get; set; }

        public string EntryGateId { get; set; } = string.Empty;
        public DateTimeOffset CheckedInAtUtc { get; set; }
        public bool HasDiscrepancy { get; set; }
        public List<string> DiscrepancyReasons { get; set; } = [];
        public bool IsOnSite { get; set; }
        public DateTimeOffset LastEventAtUtc { get; set; }

        public MusterEntryView ToView() =>
            new(TenantId, SiteId, SubjectScope, SubjectId, SubjectLabel, ContractorOrgId,
                PhotoStorageKey, BadgeVersion, EntryScanId, EntryGateId, CheckedInAtUtc,
                HasDiscrepancy, DiscrepancyReasons);
    }

}
