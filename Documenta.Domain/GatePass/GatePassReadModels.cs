using Documenta.Infrastructure.Bus;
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
    DateTimeOffset UpdatedAtUtc);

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

public sealed class InMemoryGatePassReadStore : IGatePassReadStore
{
    private sealed record MusterState(MusterEntryView Entry, bool IsOnSite, DateTimeOffset LastEventAtUtc);

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, ComplianceProfileView> _profiles = [];
    private readonly Dictionary<Guid, ContractorOrgView> _orgs = [];
    private readonly Dictionary<Guid, WorkerView> _workers = [];
    private readonly Dictionary<Guid, EquipmentView> _equipment = [];
    private readonly Dictionary<Guid, ComplianceCredentialView> _credentials = [];
    private readonly Dictionary<(string TenantId, Guid ScanId), GateLogEntryView> _gateLogs = [];
    private readonly Dictionary<(string TenantId, string SiteId, RuleSubjectScope Scope, string SubjectId), MusterState> _muster = [];
    private readonly List<EquipmentPreUseCheckView> _equipmentChecks = [];

    public event Action? Changed;

    public Task ResetAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _profiles.Clear();
            _orgs.Clear();
            _workers.Clear();
            _equipment.Clear();
            _credentials.Clear();
            _gateLogs.Clear();
            _muster.Clear();
            _equipmentChecks.Clear();
        }

        Changed?.Invoke();
        return Task.CompletedTask;
    }

    public Task ApplyEventAsync(GatePassEvent @event, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(@event);

        lock (_lock)
        {
            switch (@event)
            {
                case ComplianceProfileCreatedEvent e:
                    _profiles[e.ProfileId] = new ComplianceProfileView(
                        e.ProfileId, e.TenantId, e.Code, e.Name, e.Description, [], e.Version, e.OccurredAtUtc);
                    break;

                case ComplianceRuleAddedEvent e when _profiles.TryGetValue(e.ProfileId, out var p):
                    var updatedRules = p.Rules
                        .Where(r => !string.Equals(r.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase))
                        .Append(new ComplianceRuleDefinition(
                            e.RuleCode, e.DisplayName, e.AppliesTo, e.RequiresExpiryDate, e.WarningDaysBeforeExpiry, e.Mandatory))
                        .OrderBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    _profiles[e.ProfileId] = p with { Rules = updatedRules, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case ComplianceRuleRemovedEvent e when _profiles.TryGetValue(e.ProfileId, out var p):
                    var remaining = p.Rules
                        .Where(r => !string.Equals(r.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    _profiles[e.ProfileId] = p with { Rules = remaining, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case ContractorOrgRegisteredEvent e:
                    _orgs[e.ContractorOrgAggregateId] = new ContractorOrgView(
                        e.ContractorOrgAggregateId, e.TenantId, e.ContractorOrgId, e.Name, e.TaxId,
                        e.IsIndependent, SubjectStatus.Active, e.AllowedSiteIds, e.ContractStartUtc, e.ContractEndUtc,
                        e.Version, e.OccurredAtUtc);
                    break;

                case ContractorOrgStatusChangedEvent e when _orgs.TryGetValue(e.ContractorOrgAggregateId, out var org):
                    _orgs[e.ContractorOrgAggregateId] = org with { Status = e.Status, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case WorkerRegisteredEvent e:
                    _workers[e.WorkerId] = new WorkerView(
                        e.WorkerId, e.TenantId, e.ContractorOrgId, e.FullName, e.DocumentNumber, e.PhotoStorageKey,
                        SubjectStatus.Active, 1, e.AssignedProfileCodes, [], e.Version, e.OccurredAtUtc);
                    break;

                case WorkerProfilesAssignedEvent e when _workers.TryGetValue(e.WorkerId, out var w):
                    _workers[e.WorkerId] = w with { AssignedProfileCodes = e.AssignedProfileCodes, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case WorkerStatusChangedEvent e when _workers.TryGetValue(e.WorkerId, out var w):
                    _workers[e.WorkerId] = w with { Status = e.Status, BadgeVersion = e.BadgeVersion, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case WorkerWaiverGrantedEvent e when _workers.TryGetValue(e.WorkerId, out var w):
                    var waivers = w.Waivers
                        .Where(x => !string.Equals(x.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase))
                        .Append(new TemporaryWaiver(e.RuleCode, e.ExpiresAtUtc, e.Justification, e.ActorId, e.ActorDisplayName, e.OccurredAtUtc))
                        .ToList();
                    _workers[e.WorkerId] = w with { Waivers = waivers, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case WorkerPolicyAcknowledgedEvent e when _workers.TryGetValue(e.WorkerId, out var w):
                    var existingAcks = w.PolicyAcknowledgements ?? [];
                    var acks = existingAcks
                        .Where(a => a.PolicyDocumentId != e.PolicyDocumentId)
                        .Append(new PolicyAcknowledgement(
                            e.PolicyDocumentId, e.PolicyVersion, e.PolicyTitle, e.ActorId, e.ActorDisplayName, e.OccurredAtUtc))
                        .OrderByDescending(a => a.AcknowledgedAtUtc)
                        .ToList();
                    _workers[e.WorkerId] = w with
                    {
                        PolicyAcknowledgements = acks,
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    };
                    break;

                case EquipmentRegisteredEvent e:
                    _equipment[e.EquipmentId] = new EquipmentView(
                        e.EquipmentId, e.TenantId, e.ContractorOrgId, e.AssetCategory, e.SerialNumber, e.Label,
                        EquipmentStatus.Operational, 1, e.AssignedProfileCodes, [], e.Version, e.OccurredAtUtc);
                    break;

                case EquipmentProfilesAssignedEvent e when _equipment.TryGetValue(e.EquipmentId, out var eq):
                    _equipment[e.EquipmentId] = eq with { AssignedProfileCodes = e.AssignedProfileCodes, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case EquipmentStatusChangedEvent e when _equipment.TryGetValue(e.EquipmentId, out var eq):
                    _equipment[e.EquipmentId] = eq with { Status = e.Status, BadgeVersion = e.BadgeVersion, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case EquipmentWaiverGrantedEvent e when _equipment.TryGetValue(e.EquipmentId, out var eq):
                    var eqWaivers = eq.Waivers
                        .Where(x => !string.Equals(x.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase))
                        .Append(new TemporaryWaiver(e.RuleCode, e.ExpiresAtUtc, e.Justification, e.ActorId, e.ActorDisplayName, e.OccurredAtUtc))
                        .ToList();
                    _equipment[e.EquipmentId] = eq with { Waivers = eqWaivers, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                    break;

                case EquipmentPreUseCheckRecordedEvent e:
                    _equipmentChecks.RemoveAll(c => c.CheckId == e.CheckId);
                    _equipmentChecks.Add(new EquipmentPreUseCheckView(
                        e.CheckId,
                        e.EquipmentId,
                        e.TenantId,
                        e.ContractorOrgId,
                        e.AllPassed,
                        e.CriticalFailureDetected,
                        e.ResultingStatus,
                        e.Items,
                        e.ActorId,
                        e.ActorDisplayName,
                        e.OccurredAtUtc));
                    if (_equipment.TryGetValue(e.EquipmentId, out var checkedEq))
                    {
                        _equipment[e.EquipmentId] = checkedEq with
                        {
                            Status = e.ResultingStatus,
                            BadgeVersion = e.BadgeVersion,
                            LastPreUseCheckUtc = e.OccurredAtUtc,
                            LastPreUseCheckPassed = e.AllPassed,
                            Version = e.Version,
                            UpdatedAtUtc = e.OccurredAtUtc
                        };
                    }
                    break;

                case CredentialSubmittedEvent e:
                    _credentials[e.CredentialId] = new ComplianceCredentialView(
                        e.CredentialId, e.TenantId, e.ContractorOrgId, e.SubjectScope, e.SubjectId, e.RuleCode,
                        e.StorageKey, e.Sha256Hex, e.FileName, e.ContentType, e.PolicyNumber,
                        e.IssuedAtUtc, e.ExpiresAtUtc, CredentialStatus.Submitted,
                        e.ActorId, e.ActorDisplayName, null, null, e.Version, e.OccurredAtUtc);
                    break;

                case CredentialApprovedEvent e when _credentials.TryGetValue(e.CredentialId, out var c):
                    _credentials[e.CredentialId] = c with
                    {
                        Status = CredentialStatus.Approved,
                        ExpiresAtUtc = e.VerifiedExpiresAtUtc ?? c.ExpiresAtUtc,
                        ReviewedByDisplayName = e.ActorDisplayName,
                        ReviewNotes = e.Notes,
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    };
                    break;

                case CredentialRejectedEvent e when _credentials.TryGetValue(e.CredentialId, out var c):
                    _credentials[e.CredentialId] = c with
                    {
                        Status = CredentialStatus.Rejected,
                        ReviewedByDisplayName = e.ActorDisplayName,
                        ReviewNotes = e.Reason,
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    };
                    break;

                case CredentialRevokedEvent e when _credentials.TryGetValue(e.CredentialId, out var c):
                    _credentials[e.CredentialId] = c with
                    {
                        Status = CredentialStatus.Revoked,
                        ReviewedByDisplayName = e.ActorDisplayName,
                        ReviewNotes = e.Reason,
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    };
                    break;

                case GateAccessCheckedEvent e:
                    ApplyGateAccessChecked(e);
                    break;
            }
        }

        Changed?.Invoke();
        return Task.CompletedTask;
    }

    private void ApplyGateAccessChecked(GateAccessCheckedEvent e)
    {
        var normTenant = e.TenantId.Trim().ToLowerInvariant();
        var normSite = e.SiteId.Trim().ToLowerInvariant();

        _gateLogs[(normTenant, e.ScanId)] = new GateLogEntryView(
            e.ScanId,
            e.GateCheckAggregateId,
            e.Version,
            normTenant,
            normSite,
            e.GateId,
            e.Direction,
            e.SubjectScope,
            e.SubjectId,
            e.SubjectLabel,
            e.ContractorOrgId,
            e.PhotoStorageKey,
            e.BadgeVersion,
            e.SignatureValid,
            e.Outcome,
            e.IsOfflineSync,
            e.OfflineOutcome,
            e.HasDiscrepancy,
            e.DiscrepancyReasons,
            e.Deficiencies,
            e.Warnings,
            e.ActorId,
            e.ActorDisplayName,
            e.OccurredAtUtc,
            e.SyncedAtUtc);

        if (e.SubjectScope is not { } scope || string.IsNullOrWhiteSpace(e.SubjectId))
        {
            return;
        }

        var shouldEnter = e.Direction == GateDirection.Entry
            && (e.IsOfflineSync
                ? e.SignatureValid && string.Equals(e.OfflineOutcome, "GRANTED", StringComparison.Ordinal)
                : string.Equals(e.Outcome, "GRANTED", StringComparison.Ordinal));

        var shouldExit = e.Direction == GateDirection.Exit
            && (e.IsOfflineSync
                ? e.SignatureValid && string.Equals(e.OfflineOutcome, "GRANTED", StringComparison.Ordinal)
                : e.SignatureValid);

        if (!shouldEnter && !shouldExit)
        {
            return;
        }

        var normSubjectId = e.SubjectId.Trim().ToLowerInvariant();
        var key = (normTenant, normSite, scope, normSubjectId);
        if (_muster.TryGetValue(key, out var existing) && e.OccurredAtUtc < existing.LastEventAtUtc)
        {
            return;
        }

        if (shouldEnter)
        {
            var entry = new MusterEntryView(
                normTenant,
                normSite,
                scope,
                e.SubjectId.Trim(),
                e.SubjectLabel,
                e.ContractorOrgId,
                e.PhotoStorageKey,
                e.BadgeVersion,
                e.ScanId,
                e.GateId,
                e.OccurredAtUtc,
                e.HasDiscrepancy,
                e.DiscrepancyReasons);
            _muster[key] = new MusterState(entry, IsOnSite: true, e.OccurredAtUtc);
        }
        else
        {
            var entry = existing?.Entry ?? new MusterEntryView(
                normTenant,
                normSite,
                scope,
                e.SubjectId.Trim(),
                e.SubjectLabel,
                e.ContractorOrgId,
                e.PhotoStorageKey,
                e.BadgeVersion,
                e.ScanId,
                e.GateId,
                e.OccurredAtUtc,
                e.HasDiscrepancy,
                e.DiscrepancyReasons);
            _muster[key] = new MusterState(entry, IsOnSite: false, e.OccurredAtUtc);
        }
    }

    public Task<IReadOnlyList<ComplianceProfileView>> GetProfilesAsync(string tenantId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            IReadOnlyList<ComplianceProfileView> list = _profiles.Values
                .Where(p => string.Equals(p.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<ComplianceProfileView?> GetProfileByIdAsync(string tenantId, Guid profileId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _profiles.TryGetValue(profileId, out var p) && string.Equals(p.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                    ? p
                    : null);
        }
    }

    public Task<IReadOnlyList<ContractorOrgView>> GetContractorOrgsAsync(string tenantId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            IReadOnlyList<ContractorOrgView> list = _orgs.Values
                .Where(o => string.Equals(o.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<ContractorOrgView?> GetContractorOrgAsync(string tenantId, string contractorOrgId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(_orgs.Values.FirstOrDefault(o =>
                string.Equals(o.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(o.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public Task<IReadOnlyList<WorkerView>> GetWorkersAsync(string tenantId, string? contractorOrgId = null, CancellationToken ct = default)
    {
        lock (_lock)
        {
            IReadOnlyList<WorkerView> list = _workers.Values
                .Where(w => string.Equals(w.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
                .Where(w => string.IsNullOrWhiteSpace(contractorOrgId)
                    || string.Equals(w.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(w => w.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<WorkerView?> GetWorkerByIdAsync(string tenantId, Guid workerId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _workers.TryGetValue(workerId, out var w) && string.Equals(w.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                    ? w
                    : null);
        }
    }

    public Task<IReadOnlyList<EquipmentView>> GetEquipmentAsync(string tenantId, string? contractorOrgId = null, CancellationToken ct = default)
    {
        lock (_lock)
        {
            IReadOnlyList<EquipmentView> list = _equipment.Values
                .Where(e => string.Equals(e.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
                .Where(e => string.IsNullOrWhiteSpace(contractorOrgId)
                    || string.Equals(e.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<EquipmentView?> GetEquipmentByIdAsync(string tenantId, Guid equipmentId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _equipment.TryGetValue(equipmentId, out var eq) && string.Equals(eq.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                    ? eq
                    : null);
        }
    }

    public Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsAsync(
        string tenantId,
        string? contractorOrgId = null,
        CredentialStatus? status = null,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
            IReadOnlyList<ComplianceCredentialView> list = _credentials.Values
                .Where(c => string.Equals(c.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
                .Where(c => string.IsNullOrWhiteSpace(contractorOrgId)
                    || string.Equals(c.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase))
                .Where(c => status is null || c.Status == status)
                .OrderByDescending(c => c.UpdatedAtUtc)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<ComplianceCredentialView?> GetCredentialByIdAsync(string tenantId, Guid credentialId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _credentials.TryGetValue(credentialId, out var c) && string.Equals(c.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                    ? c
                    : null);
        }
    }

    public Task<GatePassTenantSummary> GetSummaryAsync(string tenantId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var orgs = _orgs.Values.Where(o => string.Equals(o.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)).ToList();
            var creds = _credentials.Values.Where(c => string.Equals(c.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)).ToList();
            return Task.FromResult(new GatePassTenantSummary(
                tenantId,
                _profiles.Values.Count(p => string.Equals(p.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)),
                orgs.Count,
                orgs.Count(o => o.IsIndependent),
                _workers.Values.Count(w => string.Equals(w.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)),
                _equipment.Values.Count(e => string.Equals(e.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)),
                creds.Count(c => c.Status == CredentialStatus.Submitted),
                creds.Count(c => c.Status == CredentialStatus.Approved)));
        }
    }

    public Task<IReadOnlyList<GateLogEntryView>> GetGateLogsAsync(
        string tenantId,
        string? siteId = null,
        GateDirection? direction = null,
        RuleSubjectScope? subjectScope = null,
        string? subjectId = null,
        int limit = 200,
        CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : siteId.Trim().ToLowerInvariant();
        var normSubject = string.IsNullOrWhiteSpace(subjectId) ? null : subjectId.Trim();

        lock (_lock)
        {
            IEnumerable<GateLogEntryView> query = _gateLogs.Values
                .Where(x => string.Equals(x.TenantId, normTenant, StringComparison.OrdinalIgnoreCase));

            if (normSite is not null)
            {
                query = query.Where(x => string.Equals(x.SiteId, normSite, StringComparison.OrdinalIgnoreCase));
            }

            if (direction is not null)
            {
                query = query.Where(x => x.Direction == direction.Value);
            }

            if (subjectScope is not null)
            {
                query = query.Where(x => x.SubjectScope == subjectScope.Value);
            }

            if (normSubject is not null)
            {
                query = query.Where(x => string.Equals(x.SubjectId, normSubject, StringComparison.OrdinalIgnoreCase));
            }

            query = query
                .OrderByDescending(x => x.CheckedAtUtc)
                .ThenByDescending(x => x.ChainVersion);

            if (limit > 0)
            {
                query = query.Take(limit);
            }

            IReadOnlyList<GateLogEntryView> list = query.ToList();
            return Task.FromResult(list);
        }
    }

    public Task<GateLogEntryView?> GetGateLogByScanIdAsync(string tenantId, Guid scanId, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        lock (_lock)
        {
            return Task.FromResult(_gateLogs.TryGetValue((normTenant, scanId), out var log) ? log : null);
        }
    }

    public Task<IReadOnlyList<MusterEntryView>> GetMusterEntriesAsync(
        string tenantId,
        string? siteId = null,
        RuleSubjectScope? subjectScope = null,
        CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : siteId.Trim().ToLowerInvariant();

        lock (_lock)
        {
            IEnumerable<MusterEntryView> query = _muster.Values
                .Where(m => m.IsOnSite && string.Equals(m.Entry.TenantId, normTenant, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Entry);

            if (normSite is not null)
            {
                query = query.Where(e => string.Equals(e.SiteId, normSite, StringComparison.OrdinalIgnoreCase));
            }

            if (subjectScope is not null)
            {
                query = query.Where(e => e.SubjectScope == subjectScope.Value);
            }

            IReadOnlyList<MusterEntryView> list = query
                .OrderByDescending(e => e.CheckedInAtUtc)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<IReadOnlyList<EquipmentPreUseCheckView>> GetEquipmentPreUseChecksAsync(
        string tenantId,
        Guid equipmentId,
        int limit = 50,
        CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        lock (_lock)
        {
            IReadOnlyList<EquipmentPreUseCheckView> list = _equipmentChecks
                .Where(c => string.Equals(c.TenantId, normTenant, StringComparison.OrdinalIgnoreCase) && c.EquipmentId == equipmentId)
                .OrderByDescending(c => c.InspectedAtUtc)
                .Take(limit > 0 ? limit : 50)
                .ToList();
            return Task.FromResult(list);
        }
    }
}

public sealed class GatePassReadModelProjector(IGatePassReadStore readStore)
{
    public void RegisterOn(IBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        bus.RegisterHandler<ComplianceProfileCreatedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<ComplianceRuleAddedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<ComplianceRuleRemovedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<ContractorOrgRegisteredEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<ContractorOrgStatusChangedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<WorkerRegisteredEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<WorkerProfilesAssignedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<WorkerStatusChangedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<WorkerWaiverGrantedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<WorkerPolicyAcknowledgedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<EquipmentRegisteredEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<EquipmentProfilesAssignedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<EquipmentStatusChangedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<EquipmentWaiverGrantedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<EquipmentPreUseCheckRecordedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<CredentialSubmittedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<CredentialApprovedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<CredentialRejectedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<CredentialRevokedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<GateAccessCheckedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
    }

    public async Task RebuildFromStoreAsync(IEventStore eventStore, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventStore);
        await readStore.ResetAsync(cancellationToken).ConfigureAwait(false);
        var allEvents = await eventStore.GetAllEventsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var envelope in allEvents)
        {
            if (envelope.Event is GatePassEvent gpEvent)
            {
                await readStore.ApplyEventAsync(gpEvent, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
