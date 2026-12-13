using System.Globalization;
using System.Text.Json;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Documenta.Web.Localization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Documenta.Web.Components.Pages;

public partial class ContractorWallet
{
    private sealed record ChecklistRow(
        ComplianceRuleDefinition Rule,
        ComplianceCredentialView? Credential,
        string StatusText,
        string CountdownText,
        bool HasActiveWaiver);

    private sealed record EquipmentStickerCard(
        EquipmentView Equipment,
        ClearanceDecision Decision,
        string? QrSvg);

    private sealed class EquipmentChecklistDraft
    {
        public bool HydraulicsOk { get; set; } = true;
        public bool BrakesOk { get; set; } = true;
        public bool EmergencyStopOk { get; set; } = true;
    }

    private sealed record StoredBlobResultDto(
        string StorageKey,
        string Sha256Hex,
        string ContentType,
        long SizeBytes,
        string FileName);

    private string _tenantId = GatePassSampleSeeder.DefaultTenantId;
    private IReadOnlyList<ComplianceProfileView> _profiles = [];
    private IReadOnlyList<ContractorOrgView> _orgs = [];
    private ContractorOrgView? _selectedOrg;
    private string _selectedOrgId = string.Empty;

    private IReadOnlyList<WorkerView> _orgWorkers = [];
    private WorkerView? _selectedWorker;
    private Guid? _selectedWorkerId;
    private ClearanceDecision? _workerDecision;
    private GateQrTokenResult? _workerQrToken;
    private string? _workerQrSvg;

    private IReadOnlyList<EquipmentView> _orgEquipment = [];
    private IReadOnlyList<ComplianceCredentialView> _orgCredentials = [];
    private IReadOnlyList<ChecklistRow> _checklist = [];
    private IReadOnlyList<EquipmentStickerCard> _equipmentCards = [];
    private IReadOnlyList<DocumentView> _publishedPolicies = [];
    private readonly Dictionary<Guid, EquipmentChecklistDraft> _equipmentCheckDrafts = [];

    private RuleSubjectScope _uploadScope = RuleSubjectScope.Worker;
    private string _uploadWorkerId = string.Empty;
    private string _uploadEquipmentId = string.Empty;
    private string _uploadRuleCode = string.Empty;
    private string _uploadPolicyNumber = string.Empty;
    private DateOnly _uploadIssuedDate = DateOnly.FromDateTime(DateTime.UtcNow);
    private DateOnly? _uploadExpiresDate;

    private object? _pendingBadgeToCache;
    private string? _pendingBadgeSubjectId;
    private bool _offlineControllerInitialized;

    private bool _isBusy;
    private string? _feedbackMessage;
    private string? _errorMessage;
    private bool _disposed;

    private bool IsAuthorizedWalletUser =>
        ActorService.IsAuthenticated
        && ActorService.TenantActor.CanAccessTenant(_tenantId)
        && (ActorService.TenantActor.IsPlatformAdmin
            || ActorService.TenantActor.HasRole(GatePassRole.HostAdmin)
            || ActorService.TenantActor.HasRole(GatePassRole.ContractorAdmin)
            || ActorService.TenantActor.HasRole(GatePassRole.ContractorWorker));

    private bool IsHostViewer =>
        ActorService.IsAuthenticated
        && (ActorService.TenantActor.IsPlatformAdmin
            || ActorService.TenantActor.HasRole(GatePassRole.HostAdmin));

    private bool CanManageOrgCredentials =>
        ActorService.IsAuthenticated
        && _selectedOrg is not null
        && (ActorService.TenantActor.IsPlatformAdmin
            || ActorService.TenantActor.CanManageHostTenant(_tenantId)
            || ActorService.TenantActor.CanManageContractorOrg(_tenantId, _selectedOrg.ContractorOrgId));

    private IReadOnlyList<RuleSubjectScope> AllowedUploadScopes =>
        CanManageOrgCredentials
            ? [RuleSubjectScope.ContractorOrg, RuleSubjectScope.Worker, RuleSubjectScope.Equipment]
            : [RuleSubjectScope.Worker];

    private IReadOnlyList<ComplianceRuleDefinition> AvailableRulesForUploadScope =>
        _profiles
            .SelectMany(p => p.Rules)
            .Where(r => r.AppliesTo == _uploadScope)
            .GroupBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

    protected override async Task OnInitializedAsync()
    {
        await ActorService.RefreshAsync();
        _tenantId = ResolveActiveTenant();
        await RefreshDataAsync();
        GatePassStore.Changed += OnStoreChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed || !IsAuthorizedWalletUser)
        {
            return;
        }

        if (!_offlineControllerInitialized)
        {
            _offlineControllerInitialized = true;
            try
            {
                await JS.InvokeVoidAsync("documentaGatePass.initOfflineController", _tenantId);
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException)
            {
                // Ignore prerender / loose bUnit JSInterop unavailability.
            }
        }

        if (_disposed)
        {
            return;
        }

        if (_pendingBadgeToCache is not null && !string.IsNullOrWhiteSpace(_pendingBadgeSubjectId))
        {
            var payload = _pendingBadgeToCache;
            var subjectId = _pendingBadgeSubjectId;
            _pendingBadgeToCache = null;
            _pendingBadgeSubjectId = null;

            try
            {
                await JS.InvokeVoidAsync("documentaGatePass.cacheContractorBadge", _tenantId, subjectId, payload);
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException)
            {
                // Ignore prerender / loose bUnit JSInterop unavailability.
            }
        }
    }

    private async Task RefreshDataAsync()
    {
        if (!IsAuthorizedWalletUser)
        {
            _orgs = [];
            _selectedOrg = null;
            _selectedWorker = null;
            _checklist = [];
            _equipmentCards = [];
            return;
        }

        var actor = ActorService.TenantActor;
        _profiles = await GatePassStore.GetProfilesAsync(_tenantId);
        var allOrgs = await GatePassStore.GetContractorOrgsAsync(_tenantId);

        _orgs = IsHostViewer
            ? allOrgs
            : allOrgs.Where(o => string.Equals(o.ContractorOrgId, actor.ContractorOrgId, StringComparison.OrdinalIgnoreCase)).ToList();

        if (_orgs.Count == 0)
        {
            _selectedOrg = null;
            _selectedOrgId = string.Empty;
            _orgWorkers = [];
            _selectedWorker = null;
            _checklist = [];
            _equipmentCards = [];
            return;
        }

        _selectedOrg = _orgs.FirstOrDefault(o => string.Equals(o.ContractorOrgId, _selectedOrgId, StringComparison.OrdinalIgnoreCase))
            ?? _orgs[0];
        _selectedOrgId = _selectedOrg.ContractorOrgId;

        _orgWorkers = await GatePassStore.GetWorkersAsync(_tenantId, _selectedOrg.ContractorOrgId);
        _orgEquipment = await GatePassStore.GetEquipmentAsync(_tenantId, _selectedOrg.ContractorOrgId);
        _orgCredentials = await GatePassStore.GetCredentialsAsync(_tenantId, _selectedOrg.ContractorOrgId);

        _selectedWorker = ResolveSelectedWorker(_orgWorkers, actor);
        _selectedWorkerId = _selectedWorker?.Id;

        if (!AllowedUploadScopes.Contains(_uploadScope))
        {
            _uploadScope = AllowedUploadScopes[0];
        }

        if (string.IsNullOrWhiteSpace(_uploadWorkerId) || !_orgWorkers.Any(w => w.Id.ToString() == _uploadWorkerId))
        {
            _uploadWorkerId = _selectedWorker?.Id.ToString() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(_uploadEquipmentId) || !_orgEquipment.Any(e => e.Id.ToString() == _uploadEquipmentId))
        {
            _uploadEquipmentId = _orgEquipment.Count > 0 ? _orgEquipment[0].Id.ToString() : string.Empty;
        }

        await EvaluateWorkerBadgeAndChecklistAsync();
        await EvaluateEquipmentStickersAsync();
        _publishedPolicies = DocumentReadStore.GetAllDocuments()
            .Where(d => d.Status == DocumentStatus.Published
                && string.Equals(d.TenantId, _tenantId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private WorkerView? ResolveSelectedWorker(IReadOnlyList<WorkerView> workers, TenantActorContext actor)
    {
        if (workers.Count == 0)
        {
            return null;
        }

        if (_selectedWorkerId is { } id)
        {
            var existing = workers.FirstOrDefault(w => w.Id == id);
            if (existing is not null)
            {
                return existing;
            }
        }

        var exact = workers.FirstOrDefault(w =>
            string.Equals(w.FullName, actor.DisplayName, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        var parenIdx = actor.DisplayName.IndexOf('(', StringComparison.Ordinal);
        var prefix = (parenIdx > 0 ? actor.DisplayName[..parenIdx] : actor.DisplayName).Trim();
        if (!string.IsNullOrWhiteSpace(prefix))
        {
            var prefixMatch = workers.FirstOrDefault(w =>
                w.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (prefixMatch is not null)
            {
                return prefixMatch;
            }
        }

        return workers[0];
    }

    private async Task EvaluateWorkerBadgeAndChecklistAsync()
    {
        if (_selectedWorker is null || _selectedOrg is null)
        {
            _workerDecision = null;
            _workerQrToken = null;
            _workerQrSvg = null;
            _pendingBadgeToCache = null;
            _pendingBadgeSubjectId = null;
            _checklist = [];
            return;
        }

        _workerDecision = await ClearanceEvaluator.EvaluateWorkerAsync(_tenantId, _selectedWorker.Id);

        if (_workerDecision.IsGranted)
        {
            try
            {
                _workerQrToken = await TokenService.IssueWorkerQrTokenAsync(_tenantId, _selectedWorker.Id);
                _workerQrSvg = QrRenderer.RenderSvg(_workerQrToken.Token);
                _pendingBadgeSubjectId = _selectedWorker.Id.ToString();
                _pendingBadgeToCache = new
                {
                    subjectId = _selectedWorker.Id.ToString(),
                    subjectLabel = _selectedWorker.FullName,
                    contractorOrgId = _selectedWorker.ContractorOrgId,
                    badgeVersion = _workerQrToken.BadgeVersion,
                    token = _workerQrToken.Token,
                    svgMarkup = _workerQrSvg,
                    expiresAtUtc = _workerQrToken.ExpiresAtUtc.ToString("O", CultureInfo.InvariantCulture),
                    cachedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                };
            }
            catch (DomainError)
            {
                _workerQrToken = null;
                _workerQrSvg = null;
                _pendingBadgeToCache = null;
                _pendingBadgeSubjectId = null;
            }
        }
        else
        {
            _workerQrToken = null;
            _workerQrSvg = null;
            _pendingBadgeToCache = null;
            _pendingBadgeSubjectId = null;
        }

        var now = DateTimeOffset.UtcNow;
        var assignedSet = new HashSet<string>(_selectedWorker.AssignedProfileCodes, StringComparer.OrdinalIgnoreCase);
        var rules = _profiles
            .Where(p => assignedSet.Contains(p.Code))
            .SelectMany(p => p.Rules)
            .Where(r => r.Mandatory && (r.AppliesTo == RuleSubjectScope.ContractorOrg || r.AppliesTo == RuleSubjectScope.Worker))
            .GroupBy(r => (r.AppliesTo, r.RuleCode.ToUpperInvariant()))
            .Select(g => g.First())
            .OrderBy(r => r.AppliesTo)
            .ThenBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rows = new List<ChecklistRow>(rules.Count);
        foreach (var rule in rules)
        {
            var expectedSubjectId = rule.AppliesTo == RuleSubjectScope.ContractorOrg
                ? _selectedOrg.ContractorOrgId
                : _selectedWorker.Id.ToString();

            var latest = _orgCredentials
                .Where(c => c.SubjectScope == rule.AppliesTo
                    && string.Equals(c.SubjectId, expectedSubjectId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.RuleCode, rule.RuleCode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.UpdatedAtUtc)
                .FirstOrDefault();

            var hasWaiver = _selectedWorker.Waivers.Any(w =>
                string.Equals(w.RuleCode, rule.RuleCode, StringComparison.OrdinalIgnoreCase)
                && w.ExpiresAtUtc > now);

            var statusText = latest?.Status.ToString() ?? "Missing";
            var countdownText = FormatExpiryCountdown(latest, rule, now);
            rows.Add(new ChecklistRow(rule, latest, statusText, countdownText, hasWaiver));
        }

        _checklist = rows;
    }

    private async Task EvaluateEquipmentStickersAsync()
    {
        var cards = new List<EquipmentStickerCard>(_orgEquipment.Count);
        foreach (var eq in _orgEquipment)
        {
            var decision = await ClearanceEvaluator.EvaluateEquipmentAsync(_tenantId, eq.Id);
            string? svg = null;
            if (decision.IsGranted)
            {
                try
                {
                    var token = await TokenService.IssueEquipmentQrTokenAsync(_tenantId, eq.Id);
                    svg = QrRenderer.RenderSvg(token.Token, pixelsPerModule: 4);
                }
                catch (DomainError)
                {
                    svg = null;
                }
            }

            cards.Add(new EquipmentStickerCard(eq, decision, svg));
        }

        _equipmentCards = cards;
    }

}
