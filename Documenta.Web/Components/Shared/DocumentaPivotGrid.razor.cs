using Documenta.Domain.GatePass;
using Microsoft.AspNetCore.Components;

namespace Documenta.Web.Components.Shared;

public partial class DocumentaPivotGrid
{
    [Parameter, EditorRequired] public string TenantId { get; set; } = "default";
    [Parameter, EditorRequired] public ReportActorScope Scope { get; set; } = ReportActorScope.HostWide();
    [Parameter] public int WindowDays { get; set; } = 30;
    [Parameter] public string? SiteId { get; set; }
    [Parameter] public string ActorId { get; set; } = "system";

    private ReportDatasetKind _dataset = ReportDatasetKind.Credentials;
    private string _rowDim1 = "ContractorOrg";
    private string _rowDim2 = "";
    private string _colDim1 = "Status";
    private ReportMeasureKind _measure = ReportMeasureKind.Count;
    private string _measureField = "Count";
    private bool _showFlat;
    private string? _drillRowKey;
    private string? _drillColKey;
    private PivotMatrixResult? _result;
    private IReadOnlyList<SavedReportDefinition> _savedReports = [];
    private Guid? _activeReportId;
    private string _newReportName = "";

    private IReadOnlyList<string> AllowedDims => Sandbox.GetAllowedDimensions(_dataset);
    private IReadOnlyList<string> AllowedFields => Sandbox.GetAllowedMeasureFields(_dataset);

    private string CsvDataUri => _result is null
        ? "#"
        : "data:text/csv;charset=utf-8," + Uri.EscapeDataString(ReportSandboxService.ToCsv(_result));

    private IReadOnlyList<IReadOnlyDictionary<string, string>> FilteredFlatRows
    {
        get
        {
            if (_result is null)
            {
                return [];
            }
            if (_drillRowKey is null)
            {
                return _result.FlatRows;
            }
            return _result.FlatRows.Where(r =>
            {
                var rKey = _result.RowDimensions.Count == 0
                    ? "All"
                    : string.Join(" / ", _result.RowDimensions.Select(d => r.TryGetValue(d, out var v) ? v : "—"));
                var cKey = _result.ColumnDimensions.Count == 0
                    ? "Total"
                    : string.Join(" / ", _result.ColumnDimensions.Select(d => r.TryGetValue(d, out var v) ? v : "—"));
                return string.Equals(rKey, _drillRowKey, StringComparison.OrdinalIgnoreCase)
                    && (_drillColKey is null || string.Equals(cKey, _drillColKey, StringComparison.OrdinalIgnoreCase));
            }).ToList();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        await LoadSavedReportsAsync();
        await RunQueryAsync();
    }

    private async Task LoadSavedReportsAsync()
    {
        var store = Services.GetService(typeof(ISavedReportStore)) as ISavedReportStore;
        _savedReports = store is not null
            ? await store.ListForScopeAsync(TenantId, Scope, ActorId)
            : DefaultReportPresets.ForScope(TenantId, Scope);
    }

    private async Task ApplySavedReportAsync(SavedReportDefinition report)
    {
        _activeReportId = report.Id;
        _dataset = report.Dataset;
        _rowDim1 = report.Rows.Count > 0 ? report.Rows[0] : "";
        _rowDim2 = report.Rows.Count > 1 ? report.Rows[1] : "";
        _colDim1 = report.Columns.Count > 0 ? report.Columns[0] : "";
        _measure = report.Measure;
        _measureField = report.MeasureField;
        ClearDrillDown();
        await RunQueryAsync();
    }

    private async Task SaveCurrentReportAsync()
    {
        if (string.IsNullOrWhiteSpace(_newReportName))
        {
            return;
        }
        var store = Services.GetService(typeof(ISavedReportStore)) as ISavedReportStore;
        var rowDims = new[] { _rowDim1, _rowDim2 }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToList();
        var colDims = string.IsNullOrWhiteSpace(_colDim1) ? [] : new List<string> { _colDim1 };
        var saved = new SavedReportDefinition(
            Guid.NewGuid(),
            TenantId,
            Scope.IsHostWide ? SavedReportOwnerScope.Host : SavedReportOwnerScope.Contractor,
            Scope.ContractorOrgId,
            ActorId,
            _newReportName.Trim(),
            _dataset,
            rowDims,
            colDims,
            _measure,
            _measureField,
            WindowDays,
            IsSharedWithinScope: true,
            IsPreset: false,
            DateTimeOffset.UtcNow);
        if (store is not null)
        {
            await store.SaveAsync(saved);
            await LoadSavedReportsAsync();
        }
        _activeReportId = saved.Id;
        _newReportName = "";
    }

    private async Task DeleteSavedReportAsync(Guid reportId)
    {
        var store = Services.GetService(typeof(ISavedReportStore)) as ISavedReportStore;
        if (store is not null)
        {
            await store.DeleteAsync(TenantId, reportId, Scope, ActorId);
            await LoadSavedReportsAsync();
        }
        if (_activeReportId == reportId)
        {
            _activeReportId = null;
        }
    }

    private async Task OnDatasetChangedAsync(ChangeEventArgs e)
    {
        if (Enum.TryParse<ReportDatasetKind>(e.Value?.ToString(), out var ds))
        {
            _dataset = ds;
            var dims = AllowedDims;
            _rowDim1 = dims.Count > 0 ? dims[0] : "";
            _rowDim2 = "";
            _colDim1 = dims.Count > 1 ? dims[1] : "";
            _measureField = AllowedFields.Count > 0 ? AllowedFields[0] : "Count";
            ClearDrillDown();
            await RunQueryAsync();
        }
    }

    private Task OnRow1ChangedAsync(ChangeEventArgs e) { _rowDim1 = e.Value?.ToString() ?? ""; return RunQueryAsync(); }
    private Task OnRow2ChangedAsync(ChangeEventArgs e) { _rowDim2 = e.Value?.ToString() ?? ""; return RunQueryAsync(); }
    private Task OnCol1ChangedAsync(ChangeEventArgs e) { _colDim1 = e.Value?.ToString() ?? ""; return RunQueryAsync(); }
    private Task OnMeasureChangedAsync(ChangeEventArgs e)
    {
        if (Enum.TryParse<ReportMeasureKind>(e.Value?.ToString(), out var m))
        {
            _measure = m;
        }
        return RunQueryAsync();
    }
    private Task OnMeasureFieldChangedAsync(ChangeEventArgs e) { _measureField = e.Value?.ToString() ?? "Count"; return RunQueryAsync(); }

    private void DrillDown(string rowKey, string colKey)
    {
        _drillRowKey = rowKey;
        _drillColKey = colKey;
        _showFlat = true;
    }

    private void ClearDrillDown()
    {
        _drillRowKey = null;
        _drillColKey = null;
    }

    private double GetCell(string rKey, string cKey) =>
        _result is not null && _result.Cells.TryGetValue($"{rKey}\u001f{cKey}", out var v) ? v : 0.0;

    private double GetRowTotal(string rKey) =>
        _result is not null && _result.RowTotals.TryGetValue(rKey, out var v) ? v : 0.0;

    private async Task RunQueryAsync()
    {
        var rowDims = new[] { _rowDim1, _rowDim2 }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var colDims = string.IsNullOrWhiteSpace(_colDim1) ? [] : new List<string> { _colDim1 };

        var req = new PivotQueryRequest(
            _dataset,
            rowDims,
            colDims,
            _measure,
            _measureField,
            WindowDays,
            SiteId);

        _result = await Sandbox.ExecutePivotAsync(TenantId, Scope, req);
    }
}
