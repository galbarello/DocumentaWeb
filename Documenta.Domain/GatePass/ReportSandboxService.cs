using System.Globalization;
using System.Text;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Domain.GatePass;

public enum ReportDatasetKind
{
    Credentials = 0,
    GateLogs = 1,
    WorkersEquipment = 2,
    Waivers = 3
}

public enum ReportMeasureKind
{
    Count = 0,
    Sum = 1,
    Avg = 2,
    Min = 3,
    Max = 4,
    PctOfTotal = 5
}

public sealed record ReportActorScope(bool IsHostWide, string? ContractorOrgId)
{
    public static ReportActorScope HostWide() => new(true, null);

    public static ReportActorScope Contractor(string contractorOrgId)
    {
        if (string.IsNullOrWhiteSpace(contractorOrgId))
        {
            throw DomainError.Named("forbidden-contractor-scope", "ContractorOrgId is required for contractor-scoped reports.");
        }
        return new(false, contractorOrgId.Trim());
    }
}

public sealed record PivotQueryRequest(
    ReportDatasetKind Dataset,
    IReadOnlyList<string> Rows,
    IReadOnlyList<string> Columns,
    ReportMeasureKind Measure = ReportMeasureKind.Count,
    string MeasureField = "Count",
    int WindowDays = 30,
    string? SiteId = null,
    string? ContractorOrgFilter = null,
    string? StatusFilter = null,
    bool IncludeFlatRows = true);

public sealed record PivotMatrixResult(
    string TenantId,
    ReportDatasetKind Dataset,
    IReadOnlyList<string> RowDimensions,
    IReadOnlyList<string> ColumnDimensions,
    ReportMeasureKind Measure,
    string MeasureField,
    IReadOnlyList<string> RowKeys,
    IReadOnlyList<string> ColumnKeys,
    IReadOnlyDictionary<string, double> Cells,
    IReadOnlyDictionary<string, double> RowTotals,
    IReadOnlyDictionary<string, double> ColumnTotals,
    double GrandTotal,
    IReadOnlyList<IReadOnlyDictionary<string, string>> FlatRows,
    bool Truncated);

public interface IReportSandboxService
{
    IReadOnlyList<string> GetAllowedDimensions(ReportDatasetKind dataset);
    IReadOnlyList<string> GetAllowedMeasureFields(ReportDatasetKind dataset);
    Task<PivotMatrixResult> ExecutePivotAsync(string tenantId, ReportActorScope scope, PivotQueryRequest request, DateTimeOffset? asOfUtc = null, CancellationToken ct = default);
}

/// <summary>
/// Server-side sandboxed pivot &amp; slice engine enforcing tenant/contractor boundaries,
/// allowlisted schemas, PII redaction, and cell/dimension guardrails.
/// </summary>
public sealed class ReportSandboxService(
    IGatePassReadStore readStore,
    IEmergencyWaiverRequestStore? waiverStore = null) : IReportSandboxService
{
    public const int MaxRowDimensions = 3;
    public const int MaxColumnDimensions = 2;
    public const int MaxPivotCells = 5000;
    public const int MaxFlatRows = 200;

    private static readonly IReadOnlyDictionary<ReportDatasetKind, string[]> AllowedDimensions =
        new Dictionary<ReportDatasetKind, string[]>
        {
            [ReportDatasetKind.Credentials] = ["ContractorOrg", "RuleCode", "Status", "SubjectScope", "Month"],
            [ReportDatasetKind.GateLogs] = ["ContractorOrg", "SiteId", "GateId", "Direction", "Outcome", "HasDiscrepancy", "Day"],
            [ReportDatasetKind.WorkersEquipment] = ["ContractorOrg", "SubjectType", "Status", "ProfileCode"],
            [ReportDatasetKind.Waivers] = ["ContractorOrg", "RuleCode", "Status", "SubjectScope", "Month"]
        };

    private static readonly IReadOnlyDictionary<ReportDatasetKind, string[]> AllowedMeasures =
        new Dictionary<ReportDatasetKind, string[]>
        {
            [ReportDatasetKind.Credentials] = ["Count", "ReviewHours", "DaysToExpiry"],
            [ReportDatasetKind.GateLogs] = ["Count", "DiscrepancyCount"],
            [ReportDatasetKind.WorkersEquipment] = ["Count", "ActiveWaivers"],
            [ReportDatasetKind.Waivers] = ["Count", "RequestedHours"]
        };

    public IReadOnlyList<string> GetAllowedDimensions(ReportDatasetKind dataset) =>
        AllowedDimensions.TryGetValue(dataset, out var dims) ? dims : [];

    public IReadOnlyList<string> GetAllowedMeasureFields(ReportDatasetKind dataset) =>
        AllowedMeasures.TryGetValue(dataset, out var fields) ? fields : ["Count"];

    public async Task<PivotMatrixResult> ExecutePivotAsync(
        string tenantId,
        ReportActorScope scope,
        PivotQueryRequest request,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);

        ValidateRequest(scope, request);
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var now = asOfUtc ?? DateTimeOffset.UtcNow;
        var windowDays = Math.Clamp(request.WindowDays, 1, 365);
        var windowStart = now.AddDays(-windowDays);

        var rows = await LoadSandboxedRowsAsync(normTenant, scope, request, windowStart, now, ct).ConfigureAwait(false);
        return BuildPivotMatrix(normTenant, request, rows);
    }

    public static string ToCsv(PivotMatrixResult result)
    {
        var sb = new StringBuilder();
        var rowHeader = result.RowDimensions.Count == 0 ? "All" : string.Join(" / ", result.RowDimensions);
        sb.Append(ContractorAnalyticsService.EscapeCsv(rowHeader));
        foreach (var col in result.ColumnKeys)
        {
            sb.Append(',').Append(ContractorAnalyticsService.EscapeCsv(col));
        }
        sb.AppendLine(",Total");

        foreach (var rKey in result.RowKeys)
        {
            sb.Append(ContractorAnalyticsService.EscapeCsv(rKey));
            foreach (var cKey in result.ColumnKeys)
            {
                var cellKey = $"{rKey}\u001f{cKey}";
                var val = result.Cells.TryGetValue(cellKey, out var v) ? v : 0.0;
                sb.Append(',').Append(val.ToString("0.##", CultureInfo.InvariantCulture));
            }
            var rTotal = result.RowTotals.TryGetValue(rKey, out var rt) ? rt : 0.0;
            sb.Append(',').AppendLine(rTotal.ToString("0.##", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static void ValidateRequest(ReportActorScope scope, PivotQueryRequest request)
    {
        if (request.Rows.Count > MaxRowDimensions || request.Columns.Count > MaxColumnDimensions)
        {
            throw DomainError.Named("invalid-pivot-query", $"Max dimensions exceeded (rows <= {MaxRowDimensions}, cols <= {MaxColumnDimensions}).");
        }

        if (!scope.IsHostWide && !string.IsNullOrWhiteSpace(request.ContractorOrgFilter)
            && !string.Equals(request.ContractorOrgFilter.Trim(), scope.ContractorOrgId, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainError.Named("forbidden-cross-contractor-report", "Contractors may only query their own organization's report data.");
        }

        var allowedDims = AllowedDimensions[request.Dataset];
        foreach (var dim in request.Rows.Concat(request.Columns))
        {
            if (!allowedDims.Contains(dim, StringComparer.Ordinal))
            {
                throw DomainError.Named("invalid-pivot-query", $"Dimension '{dim}' is not allowed for dataset '{request.Dataset}'.");
            }
        }

        var allowedMeasures = AllowedMeasures[request.Dataset];
        if (!allowedMeasures.Contains(request.MeasureField, StringComparer.Ordinal))
        {
            throw DomainError.Named("invalid-pivot-query", $"Measure field '{request.MeasureField}' is not allowed for dataset '{request.Dataset}'.");
        }
    }

    private async Task<List<SandboxedRow>> LoadSandboxedRowsAsync(
        string normTenant,
        ReportActorScope scope,
        PivotQueryRequest request,
        DateTimeOffset windowStart,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var orgFilter = scope.IsHostWide ? request.ContractorOrgFilter?.Trim() : scope.ContractorOrgId;
        var siteFilter = string.IsNullOrWhiteSpace(request.SiteId) ? null : request.SiteId.Trim();
        var statusFilter = string.IsNullOrWhiteSpace(request.StatusFilter) ? null : request.StatusFilter.Trim();

        return request.Dataset switch
        {
            ReportDatasetKind.Credentials => await LoadCredentialsAsync(normTenant, orgFilter, statusFilter, windowStart, now, ct).ConfigureAwait(false),
            ReportDatasetKind.GateLogs => await LoadGateLogsAsync(normTenant, orgFilter, siteFilter, statusFilter, windowStart, now, ct).ConfigureAwait(false),
            ReportDatasetKind.WorkersEquipment => await LoadSubjectsAsync(normTenant, orgFilter, statusFilter, ct).ConfigureAwait(false),
            ReportDatasetKind.Waivers => await LoadWaiversAsync(normTenant, orgFilter, statusFilter, windowStart, now, ct).ConfigureAwait(false),
            _ => []
        };
    }

    private async Task<List<SandboxedRow>> LoadCredentialsAsync(
        string tenantId, string? orgFilter, string? statusFilter, DateTimeOffset start, DateTimeOffset now, CancellationToken ct)
    {
        var creds = await readStore.GetCredentialsAsync(tenantId, orgFilter, null, ct).ConfigureAwait(false);
        return creds
            .Where(c => c.UpdatedAtUtc >= start && c.UpdatedAtUtc <= now)
            .Where(c => statusFilter is null || string.Equals(c.Status.ToString(), statusFilter, StringComparison.OrdinalIgnoreCase))
            .Select(c =>
            {
                var reviewHrs = Math.Max(0.0, (c.UpdatedAtUtc - c.IssuedAtUtc).TotalHours);
                var daysToExp = c.ExpiresAtUtc.HasValue ? (c.ExpiresAtUtc.Value - now).TotalDays : 0.0;
                return new SandboxedRow(
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["ContractorOrg"] = c.ContractorOrgId,
                        ["RuleCode"] = c.RuleCode,
                        ["Status"] = c.Status.ToString(),
                        ["SubjectScope"] = c.SubjectScope.ToString(),
                        ["Month"] = c.UpdatedAtUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                    },
                    new Dictionary<string, double>(StringComparer.Ordinal)
                    {
                        ["Count"] = 1.0,
                        ["ReviewHours"] = Math.Round(reviewHrs, 2),
                        ["DaysToExpiry"] = Math.Round(daysToExp, 1)
                    });
            }).ToList();
    }

    private async Task<List<SandboxedRow>> LoadGateLogsAsync(
        string tenantId, string? orgFilter, string? siteFilter, string? statusFilter, DateTimeOffset start, DateTimeOffset now, CancellationToken ct)
    {
        var logs = await readStore.GetGateLogsAsync(tenantId, siteFilter, null, null, null, 2000, ct).ConfigureAwait(false);
        return logs
            .Where(l => l.CheckedAtUtc >= start && l.CheckedAtUtc <= now)
            .Where(l => orgFilter is null || string.Equals(l.ContractorOrgId, orgFilter, StringComparison.OrdinalIgnoreCase))
            .Where(l => statusFilter is null || string.Equals(l.Outcome, statusFilter, StringComparison.OrdinalIgnoreCase))
            .Select(l => new SandboxedRow(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ContractorOrg"] = l.ContractorOrgId,
                    ["SiteId"] = l.SiteId,
                    ["GateId"] = l.GateId,
                    ["Direction"] = l.Direction.ToString(),
                    ["Outcome"] = l.Outcome,
                    ["HasDiscrepancy"] = l.HasDiscrepancy ? "Yes" : "No",
                    ["Day"] = l.CheckedAtUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                },
                new Dictionary<string, double>(StringComparer.Ordinal)
                {
                    ["Count"] = 1.0,
                    ["DiscrepancyCount"] = l.HasDiscrepancy ? 1.0 : 0.0
                }))
            .ToList();
    }

    private async Task<List<SandboxedRow>> LoadSubjectsAsync(string tenantId, string? orgFilter, string? statusFilter, CancellationToken ct)
    {
        var workers = await readStore.GetWorkersAsync(tenantId, orgFilter, ct).ConfigureAwait(false);
        var equip = await readStore.GetEquipmentAsync(tenantId, orgFilter, ct).ConfigureAwait(false);
        var rows = new List<SandboxedRow>(workers.Count + equip.Count);

        foreach (var w in workers)
        {
            var status = w.Status.ToString();
            if (statusFilter is not null && !string.Equals(status, statusFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            rows.Add(new SandboxedRow(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ContractorOrg"] = w.ContractorOrgId,
                    ["SubjectType"] = "Worker",
                    ["Status"] = status,
                    ["ProfileCode"] = w.AssignedProfileCodes.Count > 0 ? w.AssignedProfileCodes[0] : "None"
                },
                new Dictionary<string, double>(StringComparer.Ordinal)
                {
                    ["Count"] = 1.0,
                    ["ActiveWaivers"] = w.Waivers.Count
                }));
        }

        foreach (var e in equip)
        {
            var status = e.Status.ToString();
            if (statusFilter is not null && !string.Equals(status, statusFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            rows.Add(new SandboxedRow(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ContractorOrg"] = e.ContractorOrgId,
                    ["SubjectType"] = "Equipment",
                    ["Status"] = status,
                    ["ProfileCode"] = e.AssignedProfileCodes.Count > 0 ? e.AssignedProfileCodes[0] : "None"
                },
                new Dictionary<string, double>(StringComparer.Ordinal)
                {
                    ["Count"] = 1.0,
                    ["ActiveWaivers"] = e.Waivers.Count
                }));
        }

        return rows;
    }

    private async Task<List<SandboxedRow>> LoadWaiversAsync(
        string tenantId, string? orgFilter, string? statusFilter, DateTimeOffset start, DateTimeOffset now, CancellationToken ct)
    {
        if (waiverStore is null)
        {
            return [];
        }
        var waivers = await waiverStore.GetByTenantAsync(tenantId, null, orgFilter, ct).ConfigureAwait(false);
        return waivers
            .Where(w => w.RequestedAtUtc >= start && w.RequestedAtUtc <= now)
            .Where(w => statusFilter is null || string.Equals(w.Status.ToString(), statusFilter, StringComparison.OrdinalIgnoreCase))
            .Select(w => new SandboxedRow(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ContractorOrg"] = w.ContractorOrgId,
                    ["RuleCode"] = w.RuleCode,
                    ["Status"] = w.Status.ToString(),
                    ["SubjectScope"] = w.SubjectScope.ToString(),
                    ["Month"] = w.RequestedAtUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                },
                new Dictionary<string, double>(StringComparer.Ordinal)
                {
                    ["Count"] = 1.0,
                    ["RequestedHours"] = w.RequestedHours
                }))
            .ToList();
    }

    private static PivotMatrixResult BuildPivotMatrix(string tenantId, PivotQueryRequest request, List<SandboxedRow> rows)
    {
        var rowKeySet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var colKeySet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var buckets = new Dictionary<(string Row, string Col), List<double>>();
        var rowBuckets = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        var colBuckets = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        var allValues = new List<double>(rows.Count);

        foreach (var row in rows)
        {
            var rKey = BuildCompositeKey(row.Dimensions, request.Rows, "All");
            var cKey = BuildCompositeKey(row.Dimensions, request.Columns, "Total");
            var val = row.Measures.TryGetValue(request.MeasureField, out var mv) ? mv : 0.0;

            rowKeySet.Add(rKey);
            colKeySet.Add(cKey);
            allValues.Add(val);
            AddSample(buckets, (rKey, cKey), val);
            AddSample(rowBuckets, rKey, val);
            AddSample(colBuckets, cKey, val);
        }

        var grandSum = allValues.Sum();
        var grandTotal = Aggregate(allValues, request.Measure, grandSum);
        var cells = new Dictionary<string, double>(StringComparer.Ordinal);
        var truncated = false;

        foreach (var rKey in rowKeySet)
        {
            foreach (var cKey in colKeySet)
            {
                if (cells.Count >= MaxPivotCells)
                {
                    truncated = true;
                    break;
                }
                if (buckets.TryGetValue((rKey, cKey), out var vals))
                {
                    cells[$"{rKey}\u001f{cKey}"] = Aggregate(vals, request.Measure, grandSum);
                }
            }
            if (truncated)
            {
                break;
            }
        }

        var rowTotals = rowBuckets.ToDictionary(kv => kv.Key, kv => Aggregate(kv.Value, request.Measure, grandSum), StringComparer.OrdinalIgnoreCase);
        var colTotals = colBuckets.ToDictionary(kv => kv.Key, kv => Aggregate(kv.Value, request.Measure, grandSum), StringComparer.OrdinalIgnoreCase);
        var flatRows = request.IncludeFlatRows
            ? rows.Take(MaxFlatRows).Select(r => (IReadOnlyDictionary<string, string>)r.Dimensions).ToList()
            : [];

        return new PivotMatrixResult(
            tenantId, request.Dataset, request.Rows, request.Columns, request.Measure, request.MeasureField,
            rowKeySet.ToList(), colKeySet.ToList(), cells, rowTotals, colTotals, grandTotal, flatRows, truncated);
    }

    private static string BuildCompositeKey(IReadOnlyDictionary<string, string> dims, IReadOnlyList<string> keys, string fallback)
    {
        if (keys.Count == 0)
        {
            return fallback;
        }
        return string.Join(" / ", keys.Select(k => dims.TryGetValue(k, out var v) ? v : "—"));
    }

    private static void AddSample<TKey>(Dictionary<TKey, List<double>> dict, TKey key, double value) where TKey : notnull
    {
        if (!dict.TryGetValue(key, out var list))
        {
            list = [];
            dict[key] = list;
        }
        list.Add(value);
    }

    private static double Aggregate(IReadOnlyList<double> values, ReportMeasureKind measure, double grandSum)
    {
        if (values.Count == 0)
        {
            return 0.0;
        }
        return measure switch
        {
            ReportMeasureKind.Count => values.Count,
            ReportMeasureKind.Sum => Math.Round(values.Sum(), 2),
            ReportMeasureKind.Avg => Math.Round(values.Average(), 2),
            ReportMeasureKind.Min => Math.Round(values.Min(), 2),
            ReportMeasureKind.Max => Math.Round(values.Max(), 2),
            ReportMeasureKind.PctOfTotal => grandSum <= 0.0 ? 0.0 : Math.Round(100.0 * values.Sum() / grandSum, 2),
            _ => values.Count
        };
    }

    private sealed record SandboxedRow(
        Dictionary<string, string> Dimensions,
        Dictionary<string, double> Measures);
}
