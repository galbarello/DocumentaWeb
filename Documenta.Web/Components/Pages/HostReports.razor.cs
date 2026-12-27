using Documenta.Domain.GatePass;
using Microsoft.AspNetCore.Components;

namespace Documenta.Web.Components.Pages;

public partial class HostReports
{
    private string _tenantId = "default";
    private int _windowDays = 30;
    private string _siteFilter = "";
    private string _searchQuery = "";
    private IReadOnlyList<string> _knownSites = [];
    private TenantContractorAnalyticsReport? _report;
    private bool _disposed;

    private bool IsAuthorized => ActorService.IsAuthenticated
        && GatePassEndpoints.IsHostWideReader(ActorService.TenantActor, _tenantId);

    private string CsvExportUrl => string.IsNullOrWhiteSpace(_siteFilter)
        ? $"/api/v1/tenants/{_tenantId}/reports/contractor-behavior.csv?days={_windowDays}"
        : $"/api/v1/tenants/{_tenantId}/reports/contractor-behavior.csv?days={_windowDays}&siteId={Uri.EscapeDataString(_siteFilter)}";

    private IEnumerable<ContractorBehaviorRow> FilteredContractors =>
        (_report?.Contractors ?? []).Where(r =>
            string.IsNullOrWhiteSpace(_searchQuery)
            || r.ContractorName.Contains(_searchQuery.Trim(), StringComparison.OrdinalIgnoreCase)
            || r.ContractorOrgId.Contains(_searchQuery.Trim(), StringComparison.OrdinalIgnoreCase)
            || r.TaxId.Contains(_searchQuery.Trim(), StringComparison.OrdinalIgnoreCase));

    protected override async Task OnInitializedAsync()
    {
        GatePassStore.Changed += OnStoreChanged;
        await ActorService.RefreshAsync();
        _tenantId = ResolveActiveTenant();
        if (IsAuthorized)
        {
            await RefreshAsync();
        }
    }

    private async Task OnWindowChangedAsync(ChangeEventArgs e)
    {
        if (int.TryParse(e.Value?.ToString(), out var parsed))
        {
            _windowDays = Math.Clamp(parsed, 1, 365);
            await RefreshAsync();
        }
    }

    private async Task OnSiteChangedAsync(ChangeEventArgs e)
    {
        _siteFilter = e.Value?.ToString() ?? "";
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _tenantId = ResolveActiveTenant();
        var orgs = await GatePassStore.GetContractorOrgsAsync(_tenantId);
        _knownSites = orgs.SelectMany(o => o.AllowedSiteIds)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var resolved = await Entitlements.ResolveAsync(_tenantId);
        var includeDetails = resolved.HasFeature(EntitlementFeature.ContractorAnalytics);
        _report = await AnalyticsService.BuildReportAsync(_tenantId, _windowDays, _siteFilter, includeDetails);
    }

    private async void OnStoreChanged()
    {
        if (_disposed)
        {
            return;
        }
        await InvokeAsync(async () =>
        {
            await ActorService.RefreshAsync();
            if (IsAuthorized)
            {
                await RefreshAsync();
            }
            StateHasChanged();
        });
    }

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
