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

public partial class GateScan
{
    private async Task CacheOfflineKeysAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;
        _isBusy = true;
        try
        {
            var result = await JS.InvokeAsync<OfflineCacheRefreshResultDto?>("documentaGatePass.refreshOfflineCache", _tenantId);
            _feedbackMessage = result is not null
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Cached {result.KeyCount} JWKS key(s) and {result.SubjectCount} subject status(es) ({result.RevokedCount} revoked/inactive) for offline ES256 verification.")
                : "Offline JWKS and revocation cache refresh requested.";
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            _errorMessage = $"Failed to cache offline keys: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task VerifyAndRecordScanAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;

        if (!HasGateRole)
        {
            _errorMessage = "Gate Controller authorization is required to verify scans.";
            return;
        }

        if (!CanScanCurrentSite)
        {
            _errorMessage = $"You are not authorized to scan at site '{_siteId}'.";
            return;
        }

        var token = _tokenInput.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            _errorMessage = "Provide or scan a signed QR token before verifying.";
            return;
        }

        if (string.IsNullOrWhiteSpace(_siteId) || string.IsNullOrWhiteSpace(_gateId))
        {
            _errorMessage = "Site ID and Gate ID are required.";
            return;
        }

        _isBusy = true;
        try
        {
            if (_isOnline)
            {
                await ActorService.RefreshAsync();
                var response = await GateCheckService.ScanAsync(
                    _tenantId,
                    new GateScanRequest(token, _siteId.Trim(), _gateId.Trim(), _direction),
                    ActorService.TenantActor);

                _lastVerdict = new GateVerdictDisplay(
                    response.Outcome,
                    response.IsGranted,
                    response.Direction,
                    response.SiteId,
                    response.GateId,
                    response.SubjectScope,
                    response.SubjectId,
                    response.SubjectLabel,
                    response.ContractorOrgId,
                    response.BadgeVersion,
                    response.ValidUntilUtc,
                    response.UsedTemporaryWaiver,
                    IsOfflineVerified: false,
                    response.WasDuplicate,
                    response.Deficiencies,
                    response.Warnings,
                    response.CheckedAtUtc);

                await RefreshLogsAndMusterAsync();
                _feedbackMessage = $"Gate check recorded: {response.Outcome} for {response.SubjectLabel}.";
            }
            else
            {
                var verifyResult = await JS.InvokeAsync<OfflineVerifyResultDto?>("documentaGatePass.verifyTokenOffline", _tenantId, token);
                if (verifyResult is null)
                {
                    _errorMessage = "Offline ES256 verification returned no result. Ensure offline keys are cached.";
                    return;
                }

                var now = DateTimeOffset.UtcNow;
                var deficiencies = (verifyResult.Deficiencies ?? [])
                    .Select(d => new ClearanceDeficiency(
                        d.RuleCode ?? "OFFLINE-DENIED",
                        d.RuleName ?? "Offline Verification",
                        ParseScope(d.Scope) ?? RuleSubjectScope.Worker,
                        d.Reason ?? verifyResult.ErrorMessage ?? "Denied during offline check."))
                    .ToList();

                if (!verifyResult.IsGranted && deficiencies.Count == 0)
                {
                    deficiencies.Add(new ClearanceDeficiency(
                        verifyResult.ErrorCode ?? "OFFLINE-DENIED",
                        "Offline ES256 Verification",
                        ParseScope(verifyResult.SubjectScope) ?? RuleSubjectScope.Worker,
                        verifyResult.ErrorMessage ?? "Offline verification denied."));
                }

                var outcome = verifyResult.IsGranted ? "GRANTED" : "DENIED";
                var offlineReason = deficiencies.Count > 0
                    ? string.Join("; ", deficiencies.Select(d => $"{d.RuleCode}: {d.Reason}"))
                    : verifyResult.ErrorMessage;

                var scanItem = new
                {
                    scanId = Guid.NewGuid().ToString(),
                    token,
                    siteId = _siteId.Trim().ToLowerInvariant(),
                    gateId = _gateId.Trim(),
                    direction = (int)_direction,
                    scannedAtUtc = now.ToString("O", CultureInfo.InvariantCulture),
                    offlineOutcome = outcome,
                    offlineReason
                };

                _pendingCount = await JS.InvokeAsync<int>("documentaGatePass.queueOfflineScan", _tenantId, scanItem);

                DateTimeOffset? validUntil = verifyResult.ValidUntilUnix is { } expUnix && expUnix > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(expUnix)
                    : null;

                _lastVerdict = new GateVerdictDisplay(
                    outcome,
                    verifyResult.IsGranted,
                    _direction,
                    _siteId.Trim().ToLowerInvariant(),
                    _gateId.Trim(),
                    ParseScope(verifyResult.SubjectScope),
                    verifyResult.SubjectId ?? string.Empty,
                    string.IsNullOrWhiteSpace(verifyResult.SubjectLabel) ? "Unknown Subject" : verifyResult.SubjectLabel,
                    verifyResult.ContractorOrgId ?? string.Empty,
                    verifyResult.BadgeVersion,
                    validUntil,
                    UsedTemporaryWaiver: false,
                    IsOfflineVerified: true,
                    WasDuplicate: false,
                    deficiencies,
                    Warnings: [],
                    CheckedAtUtc: now);

                _feedbackMessage = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Offline scan verified ({outcome}) and queued in IndexedDB ({_pendingCount} pending sync).");
            }
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            _errorMessage = $"Offline verification failed: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task SyncOfflineScansAsync()
    {
        _errorMessage = null;
        _feedbackMessage = null;
        if (!_isOnline)
        {
            _errorMessage = "Cannot sync offline queue while offline.";
            return;
        }

        _isBusy = true;
        try
        {
            var syncResult = await JS.InvokeAsync<OfflineSyncResultDto?>("documentaGatePass.syncOfflineScans", _tenantId);
            await RefreshPendingCountAsync();
            await RefreshLogsAndMusterAsync();

            if (syncResult is not null)
            {
                _feedbackMessage = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Synced {syncResult.SyncedCount} offline scan(s) ({syncResult.DuplicateCount} duplicate, {syncResult.DiscrepancyCount} discrepancy).");
            }
            else
            {
                _feedbackMessage = "Offline scan sync completed.";
            }
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            _errorMessage = $"Failed to sync offline scans: {ex.Message}";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task RefreshPendingCountAsync()
    {
        try
        {
            _pendingCount = await JS.InvokeAsync<int>("documentaGatePass.getPendingScanCount", _tenantId);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            // Ignore when disconnected or in loose bUnit context.
        }
    }

    [JSInvokable]
    public async Task OnQrDetectedAsync(string token)
    {
        if (_disposed || _isBusy || string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        _tokenInput = token.Trim();
        await VerifyAndRecordScanAsync();
        if (!_disposed)
        {
            await InvokeAsync(StateHasChanged);
        }
    }

    [JSInvokable]
    public async Task OnConnectivityChanged(bool isOnline)
    {
        if (_disposed)
        {
            return;
        }

        _isOnline = isOnline;
        await RefreshPendingCountAsync();
        if (_isOnline && _pendingCount > 0 && HasGateRole)
        {
            await SyncOfflineScansAsync();
        }

        if (!_disposed)
        {
            await InvokeAsync(StateHasChanged);
        }
    }

    private static RuleSubjectScope? ParseScope(JsonElement? element)
    {
        if (element is not { } el)
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var num) && Enum.IsDefined(typeof(RuleSubjectScope), num))
        {
            return (RuleSubjectScope)num;
        }

        if (el.ValueKind == JsonValueKind.String
            && Enum.TryParse<RuleSubjectScope>(el.GetString(), ignoreCase: true, out var parsed))
        {
            return parsed;
        }

        return null;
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

        try
        {
            if (_dotNetRef is not null)
            {
                _ = JS.InvokeVoidAsync("documentaGatePass.unregisterConnectivity", _dotNetRef)
                    .AsTask()
                    .ContinueWith(
                        static t => _ = t.Exception,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            }

            _ = JS.InvokeVoidAsync("documentaGatePass.stopCamera", "gate-qr-video")
                .AsTask()
                .ContinueWith(
                    static t => _ = t.Exception,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            // Ignore JS interop failures during circuit teardown or unit tests.
        }

        _dotNetRef?.Dispose();
        _dotNetRef = null;
    }
}
