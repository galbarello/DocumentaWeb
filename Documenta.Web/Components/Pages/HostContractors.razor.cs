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

public partial class HostContractors
{
    private enum OnboardingTab
    {
        Company,
        Solo,
        Worker,
        Equipment
    }

    private sealed record WorkerRosterItem(WorkerView Worker, ClearanceDecision Decision);
    public sealed record EquipmentRosterItem(EquipmentView Equipment, ClearanceDecision Decision);

    public sealed class WaiverDraft
    {
        public string RuleCode { get; set; } = string.Empty;
        public int DurationHours { get; set; } = 24;
        public string Justification { get; set; } = string.Empty;
    }

    private string _tenantId = GatePassSampleSeeder.DefaultTenantId;
    private IReadOnlyList<ComplianceProfileView> _profiles = [];
    private IReadOnlyList<ContractorOrgView> _orgs = [];
    private IReadOnlyList<WorkerRosterItem> _workers = [];
    private IReadOnlyList<EquipmentRosterItem> _equipment = [];
    private IReadOnlyList<string> _allRuleCodes = [];

    private OnboardingTab _activeTab = OnboardingTab.Company;

    // Company form
    private string _orgSlug = string.Empty;
    private string _orgName = string.Empty;
    private string _orgTaxId = string.Empty;
    private string _orgSites = "plant-north";
    private DateTime? _orgStartDate = DateTime.UtcNow.Date;
    private DateTime? _orgEndDate = DateTime.UtcNow.Date.AddYears(1);

    // Solo form
    private string _soloSlug = string.Empty;
    private string _soloFullName = string.Empty;
    private string _soloTaxId = string.Empty;
    private string _soloDocNumber = string.Empty;
    private string _soloSites = "plant-north";
    private DateTime? _soloStartDate = DateTime.UtcNow.Date;
    private DateTime? _soloEndDate = DateTime.UtcNow.Date.AddMonths(6);
    private readonly HashSet<string> _soloSelectedProfiles = new(StringComparer.OrdinalIgnoreCase);

    // Worker form
    private string _workerOrgId = string.Empty;
    private string _workerFullName = string.Empty;
    private string _workerDocNumber = string.Empty;
    private readonly HashSet<string> _workerSelectedProfiles = new(StringComparer.OrdinalIgnoreCase);

    // Equipment form
    private string _eqOrgId = string.Empty;
    private string _eqCategory = string.Empty;
    private string _eqSerialNumber = string.Empty;
    private string _eqLabel = string.Empty;
    private readonly HashSet<string> _eqSelectedProfiles = new(StringComparer.OrdinalIgnoreCase);

    // Per-subject status & waiver state
    private readonly Dictionary<Guid, string> _orgStatusReasons = [];
    private readonly Dictionary<Guid, string> _workerStatusReasons = [];
    private readonly Dictionary<Guid, string> _eqStatusReasons = [];
    private readonly Dictionary<Guid, WaiverDraft> _workerWaivers = [];
    private readonly Dictionary<Guid, WaiverDraft> _eqWaivers = [];
    private readonly HashSet<Guid> _expandedWaiverIds = [];

    private bool _isBusy;
    private bool _disposed;
    private string? _feedbackMessage;
    private string? _errorMessage;

    private bool CanViewHostData =>
        ActorService.IsAuthenticated
        && GatePassEndpoints.IsHostWideReader(ActorService.TenantActor, _tenantId);

    private bool CanManageHost =>
        ActorService.IsAuthenticated
        && ActorService.TenantActor.CanManageHostTenant(_tenantId);

    private bool CanReviewCompliance =>
        ActorService.IsAuthenticated
        && ActorService.TenantActor.CanReviewCompliance(_tenantId);

    protected override async Task OnInitializedAsync()
    {
        await ActorService.RefreshAsync();
        _tenantId = ResolveActiveTenant();
        await RefreshAsync();
        GatePassStore.Changed += OnStoreChanged;
    }

    private async Task RefreshAsync()
    {
        if (!CanViewHostData)
        {
            _profiles = [];
            _orgs = [];
            _workers = [];
            _equipment = [];
            _allRuleCodes = [];
            return;
        }

        _profiles = await GatePassStore.GetProfilesAsync(_tenantId);
        _orgs = await GatePassStore.GetContractorOrgsAsync(_tenantId);
        _allRuleCodes = _profiles
            .SelectMany(p => p.Rules)
            .Select(r => r.RuleCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (string.IsNullOrWhiteSpace(_workerOrgId) && _orgs.Count > 0)
        {
            _workerOrgId = _orgs[0].ContractorOrgId;
        }

        if (string.IsNullOrWhiteSpace(_eqOrgId) && _orgs.Count > 0)
        {
            _eqOrgId = _orgs[0].ContractorOrgId;
        }

        var workers = await GatePassStore.GetWorkersAsync(_tenantId);
        var workerItems = new List<WorkerRosterItem>(workers.Count);
        foreach (var w in workers)
        {
            var decision = await ClearanceEvaluator.EvaluateWorkerAsync(_tenantId, w.Id);
            workerItems.Add(new WorkerRosterItem(w, decision));
        }

        _workers = workerItems;

        var equipment = await GatePassStore.GetEquipmentAsync(_tenantId);
        var eqItems = new List<EquipmentRosterItem>(equipment.Count);
        foreach (var eq in equipment)
        {
            var decision = await ClearanceEvaluator.EvaluateEquipmentAsync(_tenantId, eq.Id);
            eqItems.Add(new EquipmentRosterItem(eq, decision));
        }

        _equipment = eqItems;
    }

    private void OnStoreChanged()
    {
        if (_disposed)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            if (_disposed)
            {
                return;
            }

            await ActorService.RefreshAsync();
            await RefreshAsync();
            StateHasChanged();
        });
    }

    private async Task RegisterCompanyAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var slug = _orgSlug.Trim();
            var name = _orgName.Trim();
            await Sender.SendAsync(new RegisterContractorOrgCommand(
                Guid.NewGuid(),
                _tenantId,
                slug,
                name,
                _orgTaxId,
                isIndependent: false,
                ParseSites(_orgSites),
                ToUtcStart(_orgStartDate),
                ToUtcEnd(_orgEndDate),
                ActorService.TenantActor));

            _orgSlug = string.Empty;
            _orgName = string.Empty;
            _orgTaxId = string.Empty;
            await RefreshAsync();
            _feedbackMessage = $"Registered contractor company '{name}' ({slug.ToLowerInvariant()}).";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to register contractor company: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task RegisterSoloAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var slug = _soloSlug.Trim();
            var fullName = _soloFullName.Trim();
            await Sender.SendAsync(new RegisterSoloContractorCommand(
                Guid.NewGuid(),
                Guid.NewGuid(),
                _tenantId,
                slug,
                fullName,
                _soloTaxId,
                _soloDocNumber,
                ParseSites(_soloSites),
                _soloSelectedProfiles.ToList(),
                ToUtcStart(_soloStartDate),
                ToUtcEnd(_soloEndDate),
                photoStorageKey: null,
                ActorService.TenantActor));

            _soloSlug = string.Empty;
            _soloFullName = string.Empty;
            _soloTaxId = string.Empty;
            _soloDocNumber = string.Empty;
            _soloSelectedProfiles.Clear();
            await RefreshAsync();
            _feedbackMessage = $"Registered solo contractor '{fullName}' ({slug.ToLowerInvariant()}).";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to register solo contractor: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task RegisterWorkerAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var fullName = _workerFullName.Trim();
            await Sender.SendAsync(new RegisterWorkerCommand(
                Guid.NewGuid(),
                _tenantId,
                _workerOrgId,
                fullName,
                _workerDocNumber,
                _workerSelectedProfiles.ToList(),
                photoStorageKey: null,
                ActorService.TenantActor));

            _workerFullName = string.Empty;
            _workerDocNumber = string.Empty;
            _workerSelectedProfiles.Clear();
            await RefreshAsync();
            _feedbackMessage = $"Registered worker '{fullName}' under '{_workerOrgId}'.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to register worker: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task RegisterEquipmentAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var label = string.IsNullOrWhiteSpace(_eqLabel) ? $"{_eqCategory.Trim()} ({_eqSerialNumber.Trim()})" : _eqLabel.Trim();
            await Sender.SendAsync(new RegisterEquipmentCommand(
                Guid.NewGuid(),
                _tenantId,
                _eqOrgId,
                _eqCategory,
                _eqSerialNumber,
                label,
                _eqSelectedProfiles.ToList(),
                ActorService.TenantActor));

            _eqCategory = string.Empty;
            _eqSerialNumber = string.Empty;
            _eqLabel = string.Empty;
            _eqSelectedProfiles.Clear();
            await RefreshAsync();
            _feedbackMessage = $"Registered equipment '{label}' under '{_eqOrgId}'.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to register equipment: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

}
