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
    private async Task ChangeOrgStatusAsync(ContractorOrgView org, SubjectStatus newStatus)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var reason = GetOrCreateStatusReason(_orgStatusReasons, org.Id, string.Empty);
            await Sender.SendAsync(new ChangeContractorOrgStatusCommand(
                org.Id,
                _tenantId,
                org.Version,
                newStatus,
                reason,
                ActorService.TenantActor));

            await RefreshAsync();
            _feedbackMessage = $"Updated '{org.Name}' status to {newStatus}.";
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
            _errorMessage = $"Failed to update contractor status: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task ChangeWorkerStatusAsync(WorkerView worker, SubjectStatus newStatus)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var reason = GetOrCreateStatusReason(_workerStatusReasons, worker.Id, string.Empty);
            await Sender.SendAsync(new ChangeWorkerStatusCommand(
                worker.Id,
                _tenantId,
                worker.Version,
                newStatus,
                reason,
                ActorService.TenantActor));

            await RefreshAsync();
            _feedbackMessage = $"Updated '{worker.FullName}' status to {newStatus}.";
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
            _errorMessage = $"Failed to update worker status: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task ChangeEquipmentStatusAsync(EquipmentView eq, EquipmentStatus newStatus)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var reason = GetOrCreateStatusReason(_eqStatusReasons, eq.Id, string.Empty);
            await Sender.SendAsync(new ChangeEquipmentStatusCommand(
                eq.Id,
                _tenantId,
                eq.Version,
                newStatus,
                reason,
                ActorService.TenantActor));

            await RefreshAsync();
            _feedbackMessage = $"Updated '{eq.Label}' status to {newStatus}.";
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
            _errorMessage = $"Failed to update equipment status: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task GrantWorkerWaiverAsync(WorkerView worker)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var draft = GetOrCreateWaiverDraft(_workerWaivers, worker.Id, worker.AssignedProfileCodes);
            var expiresAtUtc = DateTimeOffset.UtcNow.AddHours(draft.DurationHours);
            await Sender.SendAsync(new GrantWorkerWaiverCommand(
                worker.Id,
                _tenantId,
                worker.Version,
                draft.RuleCode,
                expiresAtUtc,
                draft.Justification,
                ActorService.TenantActor));

            _expandedWaiverIds.Remove(worker.Id);
            await RefreshAsync();
            _feedbackMessage = $"Granted {draft.DurationHours.ToString(CultureInfo.InvariantCulture)}h emergency waiver on '{draft.RuleCode.Trim().ToUpperInvariant()}' for {worker.FullName}.";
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
            _errorMessage = $"Failed to grant worker waiver: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task GrantEquipmentWaiverAsync(EquipmentView eq)
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            await ActorService.RefreshAsync();
            var draft = GetOrCreateWaiverDraft(_eqWaivers, eq.Id, eq.AssignedProfileCodes);
            var expiresAtUtc = DateTimeOffset.UtcNow.AddHours(draft.DurationHours);
            await Sender.SendAsync(new GrantEquipmentWaiverCommand(
                eq.Id,
                _tenantId,
                eq.Version,
                draft.RuleCode,
                expiresAtUtc,
                draft.Justification,
                ActorService.TenantActor));

            _expandedWaiverIds.Remove(eq.Id);
            await RefreshAsync();
            _feedbackMessage = $"Granted {draft.DurationHours.ToString(CultureInfo.InvariantCulture)}h emergency waiver on '{draft.RuleCode.Trim().ToUpperInvariant()}' for {eq.Label}.";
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
            _errorMessage = $"Failed to grant equipment waiver: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void ToggleWaiverPanel(Guid subjectId)
    {
        if (!_expandedWaiverIds.Remove(subjectId))
        {
            _expandedWaiverIds.Add(subjectId);
        }
    }

    private static void ToggleProfileSelection(HashSet<string> set, string code, bool selected)
    {
        if (selected)
        {
            set.Add(code);
        }
        else
        {
            set.Remove(code);
        }
    }

    private static string GetOrCreateStatusReason(Dictionary<Guid, string> map, Guid id, string defaultReason)
    {
        if (!map.TryGetValue(id, out var value))
        {
            value = defaultReason;
            map[id] = value;
        }

        return value;
    }

    private WaiverDraft GetOrCreateWaiverDraft(Dictionary<Guid, WaiverDraft> map, Guid id, IReadOnlyList<string> profileCodes)
    {
        if (!map.TryGetValue(id, out var draft))
        {
            var suggestedRule = _profiles
                .Where(p => profileCodes.Contains(p.Code, StringComparer.OrdinalIgnoreCase))
                .SelectMany(p => p.Rules)
                .Select(r => r.RuleCode)
                .FirstOrDefault() ?? string.Empty;
            draft = new WaiverDraft { RuleCode = suggestedRule, DurationHours = 24 };
            map[id] = draft;
        }

        return draft;
    }

    private static IReadOnlyList<string> ParseSites(string raw) =>
        raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static DateTimeOffset? ToUtcStart(DateTime? date) =>
        date is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d.Date, DateTimeKind.Utc)) : null;

    private static DateTimeOffset? ToUtcEnd(DateTime? date) =>
        date is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d.Date.AddHours(23).AddMinutes(59).AddSeconds(59), DateTimeKind.Utc)) : null;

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

    private static string GetSubjectStatusBadge(SubjectStatus status) => status switch
    {
        SubjectStatus.Active => "badge-published",
        SubjectStatus.Suspended => "badge-draft",
        _ => "badge-overdue"
    };

    private static string GetEquipmentStatusBadge(EquipmentStatus status) => status switch
    {
        EquipmentStatus.Operational => "badge-published",
        EquipmentStatus.MaintenanceHold => "badge-draft",
        _ => "badge-overdue"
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
