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

public partial class Home
{
    private sealed record ClearanceCardItem(
        ClearanceDecision Decision,
        IReadOnlyList<string> Profiles,
        string? Subtitle);

    private string _activeTenantId = GatePassSampleSeeder.DefaultTenantId;
    private GatePassTenantSummary _summary = new(GatePassSampleSeeder.DefaultTenantId, 0, 0, 0, 0, 0, 0, 0);
    private IReadOnlyList<ComplianceProfileView> _profiles = [];
    private IReadOnlyList<ComplianceCredentialView> _pendingCredentials = [];
    private IReadOnlyList<ExpiryAlertRecord> _expiryAlerts = [];
    private IReadOnlyList<ClearanceCardItem> _clearanceItems = [];

    private bool _isBusy;
    private string? _feedbackMessage;
    private string? _errorMessage;

    private bool CanReviewCredentials =>
        ActorService.TenantActor.CanReviewCompliance(_activeTenantId);

    protected override async Task OnInitializedAsync()
    {
        await ActorService.RefreshAsync();
        _activeTenantId = ResolveActiveTenant();
        await RefreshAsync();
        GatePassStore.Changed += OnStoreChanged;
        ExpiryAlertStore.Changed += OnStoreChanged;
    }

    private async Task RefreshAsync()
    {
        var actor = ActorService.TenantActor;
        var isHostWide = actor.IsPlatformAdmin
            || actor.HasRole(GatePassRole.HostAdmin)
            || actor.HasRole(GatePassRole.HostComplianceReviewer)
            || actor.HasRole(GatePassRole.GateController)
            || actor.HasRole(GatePassRole.Auditor);
        var orgFilter = isHostWide ? null : actor.ContractorOrgId;

        var summaryTask = GatePassStore.GetSummaryAsync(_activeTenantId);
        var profilesTask = GatePassStore.GetProfilesAsync(_activeTenantId);
        var pendingTask = GatePassStore.GetCredentialsAsync(_activeTenantId, orgFilter, CredentialStatus.Submitted);
        var alertsTask = ExpiryAlertStore.GetAlertsAsync(_activeTenantId, orgFilter, includeAcknowledged: false);
        var workersTask = GatePassStore.GetWorkersAsync(_activeTenantId, orgFilter);
        var equipmentTask = GatePassStore.GetEquipmentAsync(_activeTenantId, orgFilter);

        await Task.WhenAll(summaryTask, profilesTask, pendingTask, alertsTask, workersTask, equipmentTask);

        _summary = await summaryTask;
        _profiles = await profilesTask;
        _pendingCredentials = await pendingTask;
        _expiryAlerts = await alertsTask;

        var workers = await workersTask;
        var equipment = await equipmentTask;

        var (workerDecisions, equipmentDecisions) = await ClearanceEvaluator.EvaluateBatchAsync(
            _activeTenantId, workers, equipment, orgFilter);

        var cards = new List<ClearanceCardItem>(workers.Count + equipment.Count);
        for (var i = 0; i < workers.Count; i++)
        {
            var worker = workers[i];
            cards.Add(new ClearanceCardItem(workerDecisions[i], worker.AssignedProfileCodes, $"Doc: {worker.DocumentNumber}"));
        }

        for (var i = 0; i < equipment.Count; i++)
        {
            var eq = equipment[i];
            cards.Add(new ClearanceCardItem(equipmentDecisions[i], eq.AssignedProfileCodes, $"{eq.AssetCategory} · {eq.SerialNumber}"));
        }

        _clearanceItems = cards;
    }

    private void OnStoreChanged()
    {
        _ = InvokeAsync(async () =>
        {
            await RefreshAsync();
            StateHasChanged();
        });
    }

    private async Task SeedDemoAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await GatePassSeeder.SeedAsync();
            await ExpiryAlertEvaluator.SweepTenantAsync(_activeTenantId);
            await RefreshAsync();
            _feedbackMessage = "Loaded GatePass demo data for acme-plant (Work-at-Height, Automated Ladder, Apex Industrial, Solo Contractor).";
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to load GatePass demo data: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task ApproveCredentialAsync(ComplianceCredentialView cred)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            await Sender.SendAsync(new ApproveCredentialCommand(
                cred.Id,
                cred.TenantId,
                cred.Version,
                cred.ExpiresAtUtc,
                "Approved via GatePass Hub",
                ActorService.TenantActor));
            await RefreshAsync();
            _feedbackMessage = $"Approved {cred.RuleCode} ({cred.FileName}). Clearance updated immediately.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task RejectCredentialAsync(ComplianceCredentialView cred)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            await Sender.SendAsync(new RejectCredentialCommand(
                cred.Id,
                cred.TenantId,
                cred.Version,
                "Rejected during compliance review: please upload a valid certificate.",
                ActorService.TenantActor));
            await RefreshAsync();
            _feedbackMessage = $"Rejected {cred.RuleCode} ({cred.FileName}).";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private string GetPersonaGuidance()
    {
        var actor = ActorService.TenantActor;
        if (actor.HasRole(GatePassRole.HostComplianceReviewer))
        {
            return "You can review submitted insurance & equipment certificates (four-eyes enforced) and audit live worker/equipment clearances.";
        }

        if (actor.HasRole(GatePassRole.HostAdmin))
        {
            return "You manage compliance profiles, contractor companies, solo contractors, emergency waivers (≤72h), and Host Safety Policies.";
        }

        if (actor.HasRole(GatePassRole.ContractorAdmin))
        {
            return "Scoped to your contractor organization: track your workers, equipment assets, company-level insurance inheritance, and clearance readiness.";
        }

        if (actor.HasRole(GatePassRole.GateController))
        {
            return "Door gate mode: verify live worker and equipment clearances before authorizing physical site entry. Signed QR scanning arrives in Phase 3.";
        }

        return "Read-only compliance overview. Sign in as a Host Admin, Compliance Reviewer, or Contractor to manage credentials and policies.";
    }

    private static string FormatClearance(ClearanceStatus status) => status switch
    {
        ClearanceStatus.Cleared => "Cleared",
        ClearanceStatus.ExpiringSoon => "Expiring Soon",
        _ => "Denied"
    };

    private static string GetClearanceBadgeClass(ClearanceStatus status) => status switch
    {
        ClearanceStatus.Cleared => "badge-published",
        ClearanceStatus.ExpiringSoon => "badge-draft",
        _ => "badge-overdue"
    };

    private bool CanAcknowledgeAlert(ExpiryAlertRecord alert) =>
        ActorService.TenantActor.CanManageHostTenant(_activeTenantId)
        || ActorService.TenantActor.CanReviewCompliance(_activeTenantId)
        || ActorService.TenantActor.CanManageContractorOrg(_activeTenantId, alert.ContractorOrgId);

    private async Task AcknowledgeAlertAsync(ExpiryAlertRecord alert)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            await ExpiryAlertEvaluator.AcknowledgeAsync(_activeTenantId, alert.Id, ActorService.TenantActor);
            await RefreshAsync();
            _feedbackMessage = $"Acknowledged expiry alert for {alert.SubjectLabel} ({alert.RuleCode}).";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private static string FormatBucket(ExpiryAlertBucket bucket) => bucket switch
    {
        ExpiryAlertBucket.Expired => "Expired",
        ExpiryAlertBucket.Days1 => "<= 1 Day",
        ExpiryAlertBucket.Days7 => "<= 7 Days",
        ExpiryAlertBucket.Days14 => "<= 14 Days",
        _ => "<= 30 Days"
    };

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        GatePassStore.Changed -= OnStoreChanged;
        ExpiryAlertStore.Changed -= OnStoreChanged;
    }
}
