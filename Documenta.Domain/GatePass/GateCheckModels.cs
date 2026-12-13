namespace Documenta.Domain.GatePass;

public sealed record GateScanRequest(
    string Token,
    string SiteId,
    string GateId,
    GateDirection Direction = GateDirection.Entry,
    Guid? ScanId = null);

public sealed record GateScanResponse(
    Guid ScanId,
    Guid GateAggregateId,
    string Outcome, // "GRANTED" | "DENIED"
    bool IsGranted,
    GateDirection Direction,
    string TenantId,
    string SiteId,
    string GateId,
    RuleSubjectScope? SubjectScope,
    string SubjectId,
    string SubjectLabel,
    string ContractorOrgId,
    string? PhotoStorageKey,
    int BadgeVersion,
    DateTimeOffset? ValidUntilUtc,
    bool UsedTemporaryWaiver,
    IReadOnlyList<ClearanceDeficiency> Deficiencies,
    IReadOnlyList<ClearanceWarning> Warnings,
    DateTimeOffset CheckedAtUtc,
    bool WasDuplicate);

public sealed record OfflineScanItem(
    Guid ScanId,
    string Token,
    string SiteId,
    string GateId,
    GateDirection Direction,
    DateTimeOffset ScannedAtUtc,
    string OfflineOutcome, // "GRANTED" | "DENIED"
    string? OfflineReason = null);

public sealed record OfflineScanSyncRequest(
    IReadOnlyList<OfflineScanItem> Scans);

public sealed record OfflineScanSyncItemResult(
    Guid ScanId,
    string SyncStatus, // "Synced" | "Duplicate"
    string OfflineOutcome,
    string LiveOutcome,
    bool HasDiscrepancy,
    IReadOnlyList<string> DiscrepancyReasons,
    IReadOnlyList<ClearanceDeficiency> LiveDeficiencies,
    IReadOnlyList<ClearanceWarning> LiveWarnings,
    GateDirection Direction,
    string SiteId,
    string GateId,
    string SubjectId,
    string SubjectLabel,
    DateTimeOffset ScannedAtUtc);

public sealed record OfflineScanSyncResponse(
    string TenantId,
    int TotalSubmitted,
    int SyncedCount,
    int DuplicateCount,
    int DiscrepancyCount,
    IReadOnlyList<OfflineScanSyncItemResult> Results);

