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
    private async Task OnOrgChangedAsync(ChangeEventArgs e)
    {
        _selectedOrgId = e.Value?.ToString() ?? string.Empty;
        _selectedWorkerId = null;
        _uploadWorkerId = string.Empty;
        _uploadEquipmentId = string.Empty;
        await RefreshDataAsync();
    }

    private async Task OnWorkerChangedAsync(ChangeEventArgs e)
    {
        if (Guid.TryParse(e.Value?.ToString(), out var id))
        {
            _selectedWorkerId = id;
            _uploadWorkerId = id.ToString();
            await RefreshDataAsync();
        }
    }

    private void OnUploadScopeChanged(ChangeEventArgs e)
    {
        if (Enum.TryParse<RuleSubjectScope>(e.Value?.ToString(), out var parsed)
            && AllowedUploadScopes.Contains(parsed))
        {
            _uploadScope = parsed;
        }
    }

    private async Task UploadAndSubmitCredentialAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;

        if (_selectedOrg is null)
        {
            _errorMessage = "No contractor organization is selected.";
            return;
        }

        if (!AllowedUploadScopes.Contains(_uploadScope))
        {
            _errorMessage = "You are not authorized to submit credentials for that subject scope.";
            return;
        }

        var subjectId = _uploadScope switch
        {
            RuleSubjectScope.ContractorOrg => _selectedOrg.ContractorOrgId,
            RuleSubjectScope.Worker => _uploadWorkerId,
            RuleSubjectScope.Equipment => _uploadEquipmentId,
            _ => string.Empty
        };

        if (string.IsNullOrWhiteSpace(subjectId))
        {
            _errorMessage = "Select a target subject before uploading evidence.";
            return;
        }

        if (string.IsNullOrWhiteSpace(_uploadRuleCode))
        {
            _errorMessage = "Enter a compliance rule code (e.g. WORK-AT-HEIGHT-INS).";
            return;
        }

        _isBusy = true;
        try
        {
            var stored = await JS.InvokeAsync<StoredBlobResultDto?>("documentaGatePass.uploadEvidence", _tenantId, "wallet-evidence-file");
            if (stored is null || string.IsNullOrWhiteSpace(stored.StorageKey))
            {
                _errorMessage = "Select a valid PDF, JPEG, PNG, or WEBP certificate file before submitting.";
                return;
            }

            await ActorService.RefreshAsync();
            var issuedAtUtc = new DateTimeOffset(_uploadIssuedDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            DateTimeOffset? expiresAtUtc = _uploadExpiresDate.HasValue
                ? new DateTimeOffset(_uploadExpiresDate.Value.ToDateTime(new TimeOnly(23, 59, 59), DateTimeKind.Utc))
                : null;

            await Sender.SendAsync(new SubmitCredentialCommand(
                Guid.NewGuid(),
                _tenantId,
                _selectedOrg.ContractorOrgId,
                _uploadScope,
                subjectId,
                _uploadRuleCode.Trim().ToUpperInvariant(),
                stored.StorageKey,
                stored.Sha256Hex,
                stored.FileName,
                stored.ContentType,
                string.IsNullOrWhiteSpace(_uploadPolicyNumber) ? null : _uploadPolicyNumber.Trim(),
                issuedAtUtc,
                expiresAtUtc,
                ActorService.TenantActor));

            await RefreshDataAsync();
            _feedbackMessage = $"Uploaded '{stored.FileName}' and submitted {_uploadRuleCode.Trim().ToUpperInvariant()} for compliance review.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            _errorMessage = $"Evidence upload failed: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private EquipmentChecklistDraft GetOrCreateChecklistDraft(Guid equipmentId)
    {
        if (!_equipmentCheckDrafts.TryGetValue(equipmentId, out var draft))
        {
            draft = new EquipmentChecklistDraft();
            _equipmentCheckDrafts[equipmentId] = draft;
        }
        return draft;
    }

    private async Task AcknowledgePolicyAsync(DocumentView policy)
    {
        if (_selectedWorker is null)
        {
            return;
        }

        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            await Sender.SendAsync(new AcknowledgeWorkerPolicyCommand(
                _selectedWorker.Id,
                _tenantId,
                _selectedWorker.Version,
                policy.Id,
                policy.Version,
                policy.Title,
                ActorService.TenantActor));

            await RefreshDataAsync();
            _feedbackMessage = $"Acknowledged Host policy '{policy.Title}' (v{policy.Version}) for {_selectedWorker.FullName}.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshDataAsync();
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task SubmitEquipmentPreUseCheckAsync(EquipmentView eq)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var draft = GetOrCreateChecklistDraft(eq.Id);
            IReadOnlyList<ChecklistItemAnswer> items =
            [
                new("HYDRAULICS", "Hydraulics & Structure", draft.HydraulicsOk, IsCritical: true),
                new("BRAKES", "Brakes & Stabilizers", draft.BrakesOk, IsCritical: true),
                new("ESTOP", "Emergency Stop & Guards", draft.EmergencyStopOk, IsCritical: true)
            ];

            await Sender.SendAsync(new RecordEquipmentPreUseCheckCommand(
                Guid.NewGuid(),
                eq.Id,
                _tenantId,
                eq.Version,
                items,
                ActorService.TenantActor));

            await RefreshDataAsync();
            var criticalFailed = items.Any(i => i.IsCritical && !i.Passed);
            _feedbackMessage = criticalFailed
                ? $"Critical safety failure recorded on {eq.Label}. Asset automatically placed on MaintenanceHold and QR sticker invalidated."
                : $"Daily pre-use safety checklist PASSED for {eq.Label}.";
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _errorMessage = ex.Message;
            await RefreshDataAsync();
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task PrintStickersAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("documentaGatePass.printPage");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            // Ignore in headless / test environments.
        }
    }

    private static string FormatExpiryCountdown(
        ComplianceCredentialView? credential,
        ComplianceRuleDefinition rule,
        DateTimeOffset now)
    {
        if (credential is null)
        {
            return "Not submitted";
        }

        if (credential.ExpiresAtUtc is not { } expires)
        {
            return rule.RequiresExpiryDate ? "Expiry date missing" : "Valid (no expiry)";
        }

        if (expires <= now)
        {
            var expiredDays = Math.Max(0, (int)Math.Round((now - expires).TotalDays, MidpointRounding.AwayFromZero));
            return string.Create(CultureInfo.InvariantCulture, $"Expired {expiredDays}d ago");
        }

        var daysRemaining = Math.Max(0, (int)Math.Round((expires - now).TotalDays, MidpointRounding.AwayFromZero));
        return string.Create(CultureInfo.InvariantCulture, $"Expires in {daysRemaining}d");
    }

    private static string GetCredentialStatusBadgeClass(string statusText) => statusText switch
    {
        "Approved" => "badge-published",
        "Submitted" => "badge-inreview",
        "Rejected" or "Revoked" or "Missing" => "badge-overdue",
        _ => "badge-archived"
    };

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

            await RefreshDataAsync();
            if (!_disposed)
            {
                StateHasChanged();
            }
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _disposed = true;
        GatePassStore.Changed -= OnStoreChanged;
    }
}
