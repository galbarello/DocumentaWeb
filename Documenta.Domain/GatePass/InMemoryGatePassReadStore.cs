using Documenta.Infrastructure.Normalization;

namespace Documenta.Domain.GatePass;

public sealed partial class InMemoryGatePassReadStore : IGatePassReadStore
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

    public Task<IReadOnlyList<ComplianceProfileView>> GetProfilesAsync(string tenantId, CancellationToken cancellationToken = default)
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

    public Task<ComplianceProfileView?> GetProfileByIdAsync(string tenantId, Guid profileId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _profiles.TryGetValue(profileId, out var p) && string.Equals(p.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                    ? p
                    : null);
        }
    }

    public Task<IReadOnlyList<ContractorOrgView>> GetContractorOrgsAsync(string tenantId, CancellationToken cancellationToken = default)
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

    public Task<ContractorOrgView?> GetContractorOrgAsync(string tenantId, string contractorOrgId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult(_orgs.Values.FirstOrDefault(o =>
                string.Equals(o.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(o.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public Task<IReadOnlyList<WorkerView>> GetWorkersAsync(string tenantId, string? contractorOrgId = null, CancellationToken cancellationToken = default)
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

    public Task<WorkerView?> GetWorkerByIdAsync(string tenantId, Guid workerId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _workers.TryGetValue(workerId, out var w) && string.Equals(w.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                    ? w
                    : null);
        }
    }

    public Task<IReadOnlyList<EquipmentView>> GetEquipmentAsync(string tenantId, string? contractorOrgId = null, CancellationToken cancellationToken = default)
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

    public Task<EquipmentView?> GetEquipmentByIdAsync(string tenantId, Guid equipmentId, CancellationToken cancellationToken = default)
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
        CancellationToken cancellationToken = default)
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

    public Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsForSubjectAsync(
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope subjectScope,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            var result = new List<ComplianceCredentialView>();
            foreach (var c in _credentials.Values)
            {
                if (!string.Equals(c.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var isOrgCred = c.SubjectScope == RuleSubjectScope.ContractorOrg
                    && string.Equals(c.SubjectId, contractorOrgId, StringComparison.OrdinalIgnoreCase);
                var isSubjectCred = c.SubjectScope == subjectScope
                    && string.Equals(c.SubjectId, subjectId, StringComparison.OrdinalIgnoreCase);

                if (isOrgCred || isSubjectCred)
                {
                    result.Add(c);
                }
            }

            result.Sort((a, b) => b.UpdatedAtUtc.CompareTo(a.UpdatedAtUtc));
            return Task.FromResult<IReadOnlyList<ComplianceCredentialView>>(result);
        }
    }

    public Task<ComplianceCredentialView?> GetCredentialByIdAsync(string tenantId, Guid credentialId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _credentials.TryGetValue(credentialId, out var c) && string.Equals(c.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                    ? c
                    : null);
        }
    }

    public Task<GatePassTenantSummary> GetSummaryAsync(string tenantId, CancellationToken cancellationToken = default)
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
        CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : SlugNormalizer.Normalize(siteId);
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

    public Task<GateLogEntryView?> GetGateLogByScanIdAsync(string tenantId, Guid scanId, CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            return Task.FromResult(_gateLogs.TryGetValue((normTenant, scanId), out var log) ? log : null);
        }
    }

    public Task<IReadOnlyList<MusterEntryView>> GetMusterEntriesAsync(
        string tenantId,
        string? siteId = null,
        RuleSubjectScope? subjectScope = null,
        CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : SlugNormalizer.Normalize(siteId);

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
        CancellationToken cancellationToken = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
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
