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

public partial class HostReviews
{
    private sealed class ReviewDraft
    {
        public DateTime? VerifiedExpiresAt { get; set; }
        public string Notes { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
    }

    private string _tenantId = GatePassSampleSeeder.DefaultTenantId;
    private IReadOnlyList<ComplianceCredentialView> _allCredentials = [];
    private Dictionary<string, string> _workerNames = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _equipmentLabels = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _orgNames = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<Guid, DocumentPreVerificationResult> _preVerifications = [];
    private IReadOnlyList<EmergencyWaiverRequest> _pendingWaiverRequests = [];
    private readonly Dictionary<Guid, string> _waiverNotes = [];
    private TenantAiProviderConfigView? _activeAiConfig;
    private readonly Dictionary<Guid, ReviewDraft> _drafts = [];

    private CredentialStatus? _statusFilter = CredentialStatus.Submitted;
    private bool _isBusy;
    private bool _disposed;
    private string? _feedbackMessage;
    private string? _errorMessage;

    private bool CanViewHostData =>
        ActorService.IsAuthenticated
        && (ActorService.TenantActor.CanReviewCompliance(_tenantId)
            || GatePassEndpoints.IsHostWideReader(ActorService.TenantActor, _tenantId));

    private bool CanReview =>
        ActorService.IsAuthenticated
        && ActorService.TenantActor.CanReviewCompliance(_tenantId);

    private bool CanManageWaivers =>
        ActorService.IsAuthenticated
        && ActorService.TenantActor.CanManageHostTenant(_tenantId);

    private IReadOnlyList<ComplianceCredentialView> FilteredCredentials =>
        _statusFilter is null
            ? _allCredentials
            : _allCredentials.Where(c => c.Status == _statusFilter).ToList();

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
            _allCredentials = [];
            _workerNames.Clear();
            _equipmentLabels.Clear();
            _orgNames.Clear();
            _drafts.Clear();
            return;
        }

        _allCredentials = await GatePassStore.GetCredentialsAsync(_tenantId);

        var workers = await GatePassStore.GetWorkersAsync(_tenantId);
        _workerNames = workers.ToDictionary(w => w.Id.ToString(), w => w.FullName, StringComparer.OrdinalIgnoreCase);

        var equipment = await GatePassStore.GetEquipmentAsync(_tenantId);
        _equipmentLabels = equipment.ToDictionary(e => e.Id.ToString(), e => e.Label, StringComparer.OrdinalIgnoreCase);

        var orgs = await GatePassStore.GetContractorOrgsAsync(_tenantId);
        _orgNames = orgs.ToDictionary(o => o.ContractorOrgId, o => o.Name, StringComparer.OrdinalIgnoreCase);

        var aiResults = await PreVerifyStore.GetAllForTenantAsync(_tenantId);
        _preVerifications = aiResults.ToDictionary(r => r.CredentialId, r => r);
        _activeAiConfig = await AiConfigService.GetViewAsync(_tenantId);

        var waiverStore = Services.GetService<IEmergencyWaiverRequestStore>();
        _pendingWaiverRequests = waiverStore is not null
            ? await waiverStore.GetByTenantAsync(_tenantId, EmergencyWaiverRequestStatus.Pending)
            : [];

        foreach (var cred in _allCredentials)
        {
            _ = GetOrCreateDraft(cred);
        }
    }

    private ReviewDraft GetOrCreateDraft(ComplianceCredentialView cred)
    {
        if (!_drafts.TryGetValue(cred.Id, out var draft))
        {
            draft = new ReviewDraft
            {
                VerifiedExpiresAt = cred.ExpiresAtUtc?.UtcDateTime.Date
            };
            _drafts[cred.Id] = draft;
        }

        return draft;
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

    private async Task RunAiPreVerifyAsync(ComplianceCredentialView cred)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            var result = await PreVerifyCoordinator.PreVerifyCredentialAsync(_tenantId, cred.Id);
            _preVerifications[cred.Id] = result;
            _feedbackMessage = result.Mismatches.Count > 0
                ? $"AI Pre-Verify flagged {result.Mismatches.Count} discrepancy(ies) on {cred.FileName}. Review carefully before approving."
                : $"AI Pre-Verify completed for {cred.FileName} ({(int)Math.Round(result.ConfidenceScore * 100)}% confidence). Human approval is still required.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _errorMessage = $"AI Pre-Verify failed: {ex.Message}";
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
            var draft = GetOrCreateDraft(cred);
            DateTimeOffset? verifiedExpiresAtUtc = null;
            if (draft.VerifiedExpiresAt is { } d)
            {
                verifiedExpiresAtUtc = cred.ExpiresAtUtc is { } orig && d.Date == orig.UtcDateTime.Date
                    ? orig
                    : new DateTimeOffset(DateTime.SpecifyKind(d.Date.AddHours(23).AddMinutes(59).AddSeconds(59), DateTimeKind.Utc));
            }

            await Sender.SendAsync(new ApproveCredentialCommand(
                cred.Id,
                _tenantId,
                cred.Version,
                verifiedExpiresAtUtc,
                string.IsNullOrWhiteSpace(draft.Notes) ? null : draft.Notes,
                ActorService.TenantActor));

            _drafts.Remove(cred.Id);
            await RefreshAsync();
            _feedbackMessage = $"Approved {cred.RuleCode} ({cred.FileName}) for {ResolveSubjectName(cred)}.";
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
            _errorMessage = $"Failed to approve credential: {ex.Message}";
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
            var draft = GetOrCreateDraft(cred);
            await Sender.SendAsync(new RejectCredentialCommand(
                cred.Id,
                _tenantId,
                cred.Version,
                draft.Reason,
                ActorService.TenantActor));

            _drafts.Remove(cred.Id);
            await RefreshAsync();
            _feedbackMessage = $"Rejected {cred.RuleCode} ({cred.FileName}) for {ResolveSubjectName(cred)}.";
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
            _errorMessage = $"Failed to reject credential: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task RevokeCredentialAsync(ComplianceCredentialView cred)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var draft = GetOrCreateDraft(cred);
            await Sender.SendAsync(new RevokeCredentialCommand(
                cred.Id,
                _tenantId,
                cred.Version,
                draft.Reason,
                ActorService.TenantActor));

            _drafts.Remove(cred.Id);
            await RefreshAsync();
            _feedbackMessage = $"Revoked {cred.RuleCode} ({cred.FileName}) for {ResolveSubjectName(cred)}.";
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
            _errorMessage = $"Failed to revoke credential: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private string GetWaiverNote(Guid requestId) =>
        _waiverNotes.TryGetValue(requestId, out var note) ? note : string.Empty;

    private static string FormatWaiverTimestamp(DateTimeOffset utc) =>
        $"{utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC";

    private void SetWaiverNote(Guid requestId, string? note) =>
        _waiverNotes[requestId] = note ?? string.Empty;

    private async Task ApproveWaiverRequestAsync(EmergencyWaiverRequest req)
    {
        var escalation = Services.GetService<EmergencyWaiverEscalationService>();
        if (escalation is null)
        {
            return;
        }

        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var note = GetWaiverNote(req.Id);
            var approved = await escalation.ApproveAsync(
                _tenantId,
                req.Id,
                ActorService.TenantActor,
                durationHours: req.RequestedHours,
                justification: string.IsNullOrWhiteSpace(note) ? null : note);
            _waiverNotes.Remove(req.Id);
            await RefreshAsync();
            _feedbackMessage = $"Approved {approved.RequestedHours}h emergency waiver for {approved.SubjectLabel} ({approved.RuleCode}) until {approved.WaiverExpiresAtUtc:yyyy-MM-dd HH:mm} UTC.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to approve emergency waiver: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task DenyWaiverRequestAsync(EmergencyWaiverRequest req)
    {
        var escalation = Services.GetService<EmergencyWaiverEscalationService>();
        if (escalation is null)
        {
            return;
        }

        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var note = GetWaiverNote(req.Id);
            var reason = string.IsNullOrWhiteSpace(note) ? "Denied by HostAdmin" : note;
            var denied = await escalation.DenyAsync(_tenantId, req.Id, reason, ActorService.TenantActor);
            _waiverNotes.Remove(req.Id);
            await RefreshAsync();
            _feedbackMessage = $"Denied emergency waiver request for {denied.SubjectLabel} ({denied.RuleCode}).";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _errorMessage = $"Failed to deny emergency waiver: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private int CountByStatus(CredentialStatus status) =>
        _allCredentials.Count(c => c.Status == status);

    private string ResolveSubjectName(ComplianceCredentialView cred) => cred.SubjectScope switch
    {
        RuleSubjectScope.Worker when _workerNames.TryGetValue(cred.SubjectId, out var name) => name,
        RuleSubjectScope.Equipment when _equipmentLabels.TryGetValue(cred.SubjectId, out var label) => label,
        RuleSubjectScope.ContractorOrg when _orgNames.TryGetValue(cred.SubjectId, out var orgName) => orgName,
        _ => cred.SubjectId
    };

    private static string GetCredentialBadgeClass(CredentialStatus status) => status switch
    {
        CredentialStatus.Approved => "badge-published",
        CredentialStatus.Submitted => "badge-inreview",
        CredentialStatus.Rejected => "badge-overdue",
        CredentialStatus.Revoked => "badge-overdue",
        _ => "badge-draft"
    };

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        GatePassStore.Changed -= OnStoreChanged;
    }
}
