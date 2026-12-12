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
    DateTimeOffset UpdatedAtUtc);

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
    DateTimeOffset UpdatedAtUtc);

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
}

public sealed class InMemoryGatePassReadStore : IGatePassReadStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, ComplianceProfileView> _profiles = [];
    private readonly Dictionary<Guid, ContractorOrgView> _orgs = [];
    private readonly Dictionary<Guid, WorkerView> _workers = [];
    private readonly Dictionary<Guid, EquipmentView> _equipment = [];
    private readonly Dictionary<Guid, ComplianceCredentialView> _credentials = [];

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
            }
        }

        Changed?.Invoke();
        return Task.CompletedTask;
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
        bus.RegisterHandler<EquipmentRegisteredEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<EquipmentProfilesAssignedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<EquipmentStatusChangedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<EquipmentWaiverGrantedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<CredentialSubmittedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<CredentialApprovedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<CredentialRejectedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
        bus.RegisterHandler<CredentialRevokedEvent>((e, ct) => readStore.ApplyEventAsync(e, ct));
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
