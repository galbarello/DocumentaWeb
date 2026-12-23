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
    private sealed record DemoBadgeOption(
        string Key,
        string Label,
        string Token,
        bool IsDisabled,
        string? TargetSiteId = null);

    private sealed record GateVerdictDisplay(
        string Outcome,
        bool IsGranted,
        GateDirection Direction,
        string SiteId,
        string GateId,
        RuleSubjectScope? SubjectScope,
        string SubjectId,
        string SubjectLabel,
        string ContractorOrgId,
        int BadgeVersion,
        DateTimeOffset? ValidUntilUtc,
        bool UsedTemporaryWaiver,
        bool IsOfflineVerified,
        bool WasDuplicate,
        IReadOnlyList<ClearanceDeficiency> Deficiencies,
        IReadOnlyList<ClearanceWarning> Warnings,
        DateTimeOffset CheckedAtUtc);

    private sealed record CameraStartResultDto(
        bool CameraActive,
        bool BarcodeDetectorSupported,
        string? Message);

    private sealed record OfflineCacheRefreshResultDto(
        int KeyCount,
        int SubjectCount,
        int RevokedCount,
        string? CachedAtUtc);

    private sealed record OfflineVerifyDeficiencyDto(
        string? RuleCode,
        string? RuleName,
        JsonElement? Scope,
        string? Reason);

    private sealed record OfflineVerifyResultDto(
        bool IsGranted,
        string? Outcome,
        JsonElement? SubjectScope,
        string? SubjectId,
        string? SubjectLabel,
        string? ContractorOrgId,
        int BadgeVersion,
        long? ValidUntilUnix,
        IReadOnlyList<OfflineVerifyDeficiencyDto>? Deficiencies,
        string? ErrorCode,
        string? ErrorMessage);

    private sealed record OfflineSyncResultDto(
        int TotalSubmitted,
        int SyncedCount,
        int DuplicateCount,
        int DiscrepancyCount);

    private const string FallbackTamperedJws =
        "eyJhbGciOiJFUzI1NiIsImtpZCI6InRhbXBlcmVkIn0." +
        "eyJ0aWQiOiJhY21lLXBsYW50Iiwic3ViIjoiQUFBQUFBQUFBQUFBQUFBQUFBQUFBQSIsInR5cCI6IndvcmtlciIsIm9yZyI6ImFwZXgtY29udHJhY3RvcnMiLCJ2ZXIiOjEsImxibCI6IlRhbXBlcmVkIERlbW8iLCJwcmYiOltdLCJpYXQiOjE3MDAwMDAwMDAsImV4cCI6MTk5OTk5OTk5OX0." +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private string _tenantId = GatePassSampleSeeder.DefaultTenantId;
    private string _siteId = "plant-north";
    private string _gateId = "gate-n1";
    private GateDirection _direction = GateDirection.Entry;
    private string _tokenInput = string.Empty;
    private string _selectedDemoKey = string.Empty;

    private bool _isOnline = true;
    private int _pendingCount;
    private bool _cameraActive;
    private bool _barcodeSupported = true;
    private string? _cameraStatusMessage;

    private bool _isBusy;
    private string? _feedbackMessage;
    private string? _errorMessage;

    private GateVerdictDisplay? _lastVerdict;
    private IReadOnlyList<DemoBadgeOption> _demoOptions = [];
    private IReadOnlyList<GateLogEntryView> _logs = [];
    private MusterListResponse? _muster;

    private DotNetObjectReference<GateScan>? _dotNetRef;
    private bool _disposed;

    private bool HasGateRole =>
        ActorService.IsAuthenticated
        && ActorService.TenantActor.CanScanAtGate(_tenantId);

    private bool CanScanCurrentSite =>
        ActorService.IsAuthenticated
        && ActorService.TenantActor.CanScanAtGate(_tenantId, _siteId);

    protected override async Task OnInitializedAsync()
    {
        await ActorService.RefreshAsync();
        _tenantId = ResolveActiveTenant();
        if (!string.IsNullOrWhiteSpace(ActorService.TenantActor.AssignedSiteId))
        {
            _siteId = ActorService.TenantActor.AssignedSiteId;
        }

        await RefreshDataAsync();
        GatePassStore.Changed += OnStoreChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || _disposed)
        {
            return;
        }

        _dotNetRef = DotNetObjectReference.Create(this);
        try
        {
            await JS.InvokeVoidAsync("documentaGatePass.registerConnectivity", _dotNetRef);
            await JS.InvokeVoidAsync("documentaGatePass.initOfflineController", _tenantId);
            if (Nav.Uri.Contains("kiosk=1", StringComparison.OrdinalIgnoreCase))
            {
                await JS.InvokeAsync<bool>("documentaInstall.requestWakeLock");
            }
            await RefreshPendingCountAsync();
            if (!_disposed)
            {
                StateHasChanged();
            }
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            // Ignore prerender or loose bUnit JSInterop unavailability.
        }
    }

    private async Task RefreshDataAsync()
    {
        if (!HasGateRole)
        {
            _demoOptions = [];
            _logs = [];
            _muster = null;
            return;
        }

        await LoadDemoOptionsAsync();
        await RefreshLogsAndMusterAsync();
    }

    private async Task RefreshLogsAndMusterAsync()
    {
        if (!HasGateRole)
        {
            return;
        }

        _logs = await GatePassStore.GetGateLogsAsync(_tenantId, limit: 25);
        _muster = await GateCheckService.GetMusterAsync(_tenantId);
    }

    private async Task LoadDemoOptionsAsync()
    {
        var options = new List<DemoBadgeOption>();
        string? sampleTokenForTampering = null;

        var workers = await GatePassStore.GetWorkersAsync(_tenantId);
        foreach (var worker in workers)
        {
            try
            {
                var qr = await TokenService.IssueWorkerQrTokenAsync(_tenantId, worker.Id);
                sampleTokenForTampering ??= qr.Token;
                options.Add(new DemoBadgeOption(
                    $"worker:{worker.Id:N}",
                    $"{worker.FullName} (Worker — Cleared)",
                    qr.Token,
                    IsDisabled: false));

                if (string.Equals(worker.ContractorOrgId, "solo-mendez", StringComparison.OrdinalIgnoreCase))
                {
                    options.Add(new DemoBadgeOption(
                        $"solo-south:{worker.Id:N}",
                        "Carlos Mendez @ plant-south (Site Denied)",
                        qr.Token,
                        IsDisabled: false,
                        TargetSiteId: "plant-south"));
                }
            }
            catch (DomainError ex) when (ex.Name == "clearance-denied")
            {
                options.Add(new DemoBadgeOption(
                    $"worker-denied:{worker.Id:N}",
                    $"{worker.FullName} [Denied — cannot mint QR]",
                    string.Empty,
                    IsDisabled: true));

                if (string.Equals(worker.ContractorOrgId, "solo-mendez", StringComparison.OrdinalIgnoreCase))
                {
                    options.Add(new DemoBadgeOption(
                        $"solo-south-denied:{worker.Id:N}",
                        "Carlos Mendez @ plant-south (Site Denied) [Denied — cannot mint QR]",
                        string.Empty,
                        IsDisabled: true));
                }
            }
        }

        var equipment = await GatePassStore.GetEquipmentAsync(_tenantId);
        foreach (var eq in equipment)
        {
            try
            {
                var qr = await TokenService.IssueEquipmentQrTokenAsync(_tenantId, eq.Id);
                sampleTokenForTampering ??= qr.Token;
                options.Add(new DemoBadgeOption(
                    $"eq:{eq.Id:N}",
                    $"{eq.Label} (Equipment — Cleared)",
                    qr.Token,
                    IsDisabled: false));
            }
            catch (DomainError ex) when (ex.Name == "clearance-denied")
            {
                options.Add(new DemoBadgeOption(
                    $"eq-denied:{eq.Id:N}",
                    $"{eq.Label} [Denied — cannot mint QR]",
                    string.Empty,
                    IsDisabled: true));
            }
        }

        var tamperedToken = BuildTamperedToken(sampleTokenForTampering);
        options.Add(new DemoBadgeOption(
            "tampered-es256",
            "Tampered ES256 Signature (Denied)",
            tamperedToken,
            IsDisabled: false));

        _demoOptions = options;
    }

    private static string BuildTamperedToken(string? validToken)
    {
        if (string.IsNullOrWhiteSpace(validToken))
        {
            return FallbackTamperedJws;
        }

        var parts = validToken.Split('.');
        if (parts.Length != 3 || parts[2].Length == 0)
        {
            return FallbackTamperedJws;
        }

        var sigChars = parts[2].ToCharArray();
        sigChars[^1] = sigChars[^1] == 'A' ? 'B' : 'A';
        return $"{parts[0]}.{parts[1]}.{new string(sigChars)}";
    }

    private void OnDemoOptionChanged(ChangeEventArgs e)
    {
        var key = e.Value?.ToString() ?? string.Empty;
        _selectedDemoKey = key;
        var selected = _demoOptions.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.Ordinal));
        if (selected is null || selected.IsDisabled)
        {
            return;
        }

        _tokenInput = selected.Token;
        if (!string.IsNullOrWhiteSpace(selected.TargetSiteId))
        {
            _siteId = selected.TargetSiteId;
        }
    }

    private void ClearTokenInput()
    {
        _tokenInput = string.Empty;
        _selectedDemoKey = string.Empty;
        _errorMessage = null;
    }

    private async Task StartCameraAsync()
    {
        _errorMessage = null;
        _cameraStatusMessage = null;
        if (_dotNetRef is null)
        {
            _dotNetRef = DotNetObjectReference.Create(this);
        }

        try
        {
            var result = await JS.InvokeAsync<CameraStartResultDto?>("documentaGatePass.startCamera", "gate-qr-video", _dotNetRef);
            if (result is not null)
            {
                _cameraActive = result.CameraActive;
                _barcodeSupported = result.BarcodeDetectorSupported;
                _cameraStatusMessage = result.Message;
            }
            else
            {
                _cameraActive = false;
                _cameraStatusMessage = "Camera preview unavailable in this environment. Paste a QR token or choose a demo badge.";
            }
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            _cameraActive = false;
            _cameraStatusMessage = $"Camera could not start: {ex.Message}";
        }
    }

    private async Task StopCameraAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("documentaGatePass.stopCamera", "gate-qr-video");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            // Ignore when disconnected.
        }
        finally
        {
            _cameraActive = false;
            _cameraStatusMessage = "Camera stopped.";
        }
    }

}
