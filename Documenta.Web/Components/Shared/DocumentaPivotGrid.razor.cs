using System.Globalization;
using System.Text.Json;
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
    private List<string> _rowDims = ["ContractorOrg"];
    private List<string> _colDims = ["Status"];
    private ReportMeasureKind _measure = ReportMeasureKind.Count;
    private string _measureField = "Count";
    private string _statusFilter = "";

    private bool _showFlat;
    private bool _showFieldsPanel;
    private bool _showFormatPanel;
    private bool _showOptionsPanel;
    private bool _isFullscreen;

    private string _theme = "striped";
    private bool _isCompact;
    private bool _showTotals = true;
    private bool _sortDesc;
    private bool _sortByTotal;

    private int _decimals;
    private string _valueSuffix = "";
    private string _condOp = "none";
    private double _condThreshold = 1;
    private string _condTone = "danger";

    private string? _draggedField;
    private string? _drillRowKey;
    private string? _drillColKey;
    private PivotMatrixResult? _result;
    private IReadOnlyList<SavedReportDefinition> _savedReports = [];
    private Guid? _activeReportId;
    private string _newReportName = "";

    private IReadOnlyList<string> AllowedDims => Sandbox.GetAllowedDimensions(_dataset);
    private IReadOnlyList<string> AllowedFields => Sandbox.GetAllowedMeasureFields(_dataset);
    private IReadOnlyList<string> AvailableDims => AllowedDims
        .Where(d => !_rowDims.Contains(d, StringComparer.Ordinal) && !_colDims.Contains(d, StringComparer.Ordinal))
        .ToList();

    private string ContainerClass => _isFullscreen ? "card u-mt-14 pivot-fullscreen" : "card u-mt-14";

    private string TableClass =>
        $"data-table pivot-theme-{_theme}{(_isCompact ? " pivot-compact" : "")}";

    private string CsvDataUri => _result is null
        ? "#"
        : "data:text/csv;charset=utf-8," + Uri.EscapeDataString(ReportSandboxService.ToCsv(_result));

    private string JsonDataUri => _result is null
        ? "#"
        : "data:application/json;charset=utf-8," + Uri.EscapeDataString(JsonSerializer.Serialize(_result));

    private IReadOnlyList<string> SortedRowKeys
    {
        get
        {
            if (_result is null)
            {
                return [];
            }
            IEnumerable<string> keys = _result.RowKeys;
            if (_sortByTotal)
            {
                keys = _sortDesc
                    ? keys.OrderByDescending(k => GetRowTotal(k))
                    : keys.OrderBy(k => GetRowTotal(k));
            }
            else
            {
                keys = _sortDesc
                    ? keys.OrderByDescending(k => k, StringComparer.OrdinalIgnoreCase)
                    : keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
            }
            return keys.ToList();
        }
    }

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

    private void TogglePanel(string panel)
    {
        _showFieldsPanel = panel == "fields" && !_showFieldsPanel;
        _showFormatPanel = panel == "format" && !_showFormatPanel;
        _showOptionsPanel = panel == "options" && !_showOptionsPanel;
    }

    private void ToggleSort(bool byTotal)
    {
        if (_sortByTotal == byTotal)
        {
            _sortDesc = !_sortDesc;
        }
        else
        {
            _sortByTotal = byTotal;
            _sortDesc = byTotal;
        }
    }

    private void StartDrag(string field) => _draggedField = field;

    private async Task DropToRowsAsync()
    {
        if (!string.IsNullOrWhiteSpace(_draggedField))
        {
            await AddRowDimAsync(_draggedField);
            _draggedField = null;
        }
    }

    private async Task DropToColsAsync()
    {
        if (!string.IsNullOrWhiteSpace(_draggedField))
        {
            await AddColDimAsync(_draggedField);
            _draggedField = null;
        }
    }

    private async Task DropToAvailableAsync()
    {
        if (!string.IsNullOrWhiteSpace(_draggedField))
        {
            _rowDims.Remove(_draggedField);
            _colDims.Remove(_draggedField);
            _draggedField = null;
            await RunQueryAsync();
        }
    }

    private async Task AddRowDimAsync(string dim)
    {
        _colDims.Remove(dim);
        if (!_rowDims.Contains(dim, StringComparer.Ordinal) && _rowDims.Count < ReportSandboxService.MaxRowDimensions)
        {
            _rowDims.Add(dim);
            await RunQueryAsync();
        }
    }

    private async Task AddColDimAsync(string dim)
    {
        _rowDims.Remove(dim);
        if (!_colDims.Contains(dim, StringComparer.Ordinal) && _colDims.Count < ReportSandboxService.MaxColumnDimensions)
        {
            _colDims.Add(dim);
            await RunQueryAsync();
        }
    }

    private async Task RemoveDimAsync(string dim)
    {
        _rowDims.Remove(dim);
        _colDims.Remove(dim);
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
        _rowDims = [.. report.Rows];
        _colDims = [.. report.Columns];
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
        var saved = new SavedReportDefinition(
            Guid.NewGuid(),
            TenantId,
            Scope.IsHostWide ? SavedReportOwnerScope.Host : SavedReportOwnerScope.Contractor,
            Scope.ContractorOrgId,
            ActorId,
            _newReportName.Trim(),
            _dataset,
            [.. _rowDims],
            [.. _colDims],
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
            _rowDims = dims.Count > 0 ? [dims[0]] : [];
            _colDims = dims.Count > 1 ? [dims[1]] : [];
            _measureField = AllowedFields.Count > 0 ? AllowedFields[0] : "Count";
            _statusFilter = "";
            ClearDrillDown();
            await RunQueryAsync();
        }
    }

    private Task OnMeasureChangedAsync(ChangeEventArgs e)
    {
        if (Enum.TryParse<ReportMeasureKind>(e.Value?.ToString(), out var m))
        {
            _measure = m;
        }
        return RunQueryAsync();
    }

    private Task OnMeasureFieldChangedAsync(ChangeEventArgs e)
    {
        _measureField = e.Value?.ToString() ?? "Count";
        return RunQueryAsync();
    }

    private Task OnStatusFilterChangedAsync(ChangeEventArgs e)
    {
        _statusFilter = e.Value?.ToString() ?? "";
        return RunQueryAsync();
    }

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

    private double GetColTotal(string cKey) =>
        _result is not null && _result.ColumnTotals.TryGetValue(cKey, out var v) ? v : 0.0;

    private string FormatValue(double val)
    {
        var fmt = _decimals switch { 1 => "N1", 2 => "N2", _ => "N0" };
        var suffix = _measure == ReportMeasureKind.PctOfTotal && string.IsNullOrEmpty(_valueSuffix)
            ? "%"
            : _valueSuffix;
        return val.ToString(fmt, CultureInfo.InvariantCulture) + suffix;
    }

    private string GetCellClass(double val)
    {
        var matched = _condOp switch
        {
            "gte" => val >= _condThreshold,
            "lte" => val <= _condThreshold,
            _ => false
        };
        return matched ? $"pivot-cell-{_condTone}" : "";
    }

    private async Task RunQueryAsync()
    {
        var req = new PivotQueryRequest(
            _dataset,
            [.. _rowDims],
            [.. _colDims],
            _measure,
            _measureField,
            WindowDays,
            SiteId,
            StatusFilter: string.IsNullOrWhiteSpace(_statusFilter) ? null : _statusFilter);

        _result = await Sandbox.ExecutePivotAsync(TenantId, Scope, req);
    }
}
