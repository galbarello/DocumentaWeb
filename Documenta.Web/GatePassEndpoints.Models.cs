using Documenta.Domain.GatePass;

namespace Documenta.Web;

internal static partial class GatePassEndpoints
{
    internal sealed record CreateProfileRequest(string Code, string Name, string? Description);
    internal sealed record AddRuleRequest(
        string RuleCode,
        string DisplayName,
        RuleSubjectScope AppliesTo,
        bool RequiresExpiryDate = true,
        int WarningDaysBeforeExpiry = 30,
        bool Mandatory = true,
        int? ExpectedVersion = null,
        RulePeriodicity Periodicity = RulePeriodicity.FixedOrAnnual,
        int DueDayOfMonth = 15,
        int GraceDays = 5);
    internal sealed record RegisterContractorRequest(
        string ContractorOrgId,
        string Name,
        string? TaxId,
        bool IsIndependent,
        IReadOnlyList<string>? AllowedSiteIds,
        DateTimeOffset? ContractStartUtc,
        DateTimeOffset? ContractEndUtc);
    internal sealed record RegisterSoloRequest(
        string ContractorOrgId,
        string FullName,
        string? TaxId,
        string DocumentNumber,
        IReadOnlyList<string>? AllowedSiteIds,
        IReadOnlyList<string>? AssignedProfileCodes,
        DateTimeOffset? ContractStartUtc,
        DateTimeOffset? ContractEndUtc,
        string? PhotoStorageKey);
    internal sealed record RegisterWorkerRequest(
        string ContractorOrgId,
        string FullName,
        string DocumentNumber,
        IReadOnlyList<string>? AssignedProfileCodes,
        string? PhotoStorageKey);
    internal sealed record RegisterEquipmentRequest(
        string ContractorOrgId,
        string AssetCategory,
        string SerialNumber,
        string Label,
        IReadOnlyList<string>? AssignedProfileCodes);
    internal sealed record ChangeSubjectStatusRequest(SubjectStatus Status, string Reason, int? ExpectedVersion = null);
    internal sealed record ChangeEquipmentStatusRequest(EquipmentStatus Status, string Reason, int? ExpectedVersion = null);
    internal sealed record GrantWaiverRequest(string RuleCode, DateTimeOffset ExpiresAtUtc, string Justification, int? ExpectedVersion = null);
    internal sealed record SubmitCredentialRequest(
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
        string? BillingPeriod = null);
    internal sealed record ApproveCredentialRequest(DateTimeOffset? VerifiedExpiresAtUtc, string? Notes, int? ExpectedVersion = null);
    internal sealed record RejectOrRevokeCredentialRequest(string Reason, int? ExpectedVersion = null);
}
