using System.Globalization;
using System.Text;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Domain.GatePass;

public sealed record ContractorAnalyticsSummary(
    int TotalContractors,
    int ActiveWorkers,
    int ActiveEquipment,
    double FleetReadinessPct,
    double FirstPassApprovalPct,
    double GateDenialPct,
    double WaiverDependencyPct,
    double OfflineDiscrepancyPct,
    double EquipmentPreUsePct,
    int ApHoldCount,
    double ApHoldRatePct,
    int Expiring7dCount,
    int Expiring14dCount,
    int Expiring30dCount,
    double ReviewMedianHours,
    double ReviewP95Hours);

public sealed record ContractorBehaviorRow(
    string ContractorOrgId,
    string ContractorName,
    string TaxId,
    int WorkersCount,
    int EquipmentCount,
    double ReadinessPct,
    double FirstPassApprovalPct,
    double ReworkPct,
    int GateDenialsCount,
    double GateDenialPct,
    int WaiverCount,
    double WaiverDependencyPct,
    double EquipmentPreUsePct,
    bool ApOnHold,
    int Expiring7dCount,
    double CompositeRiskScore,
    string RiskGrade);

public sealed record RuleFailureRow(
    string RuleCode,
    int TotalReviewed,
    int RejectedCount,
    double ReworkPct);

public sealed record DailyGateTrendPoint(
    DateOnly Date,
    int EntryCount,
    int DeniedCount);

public sealed record TenantContractorAnalyticsReport(
    string TenantId,
    int WindowDays,
    string? SiteId,
    bool IsFullReport,
    DateTimeOffset GeneratedAtUtc,
    ContractorAnalyticsSummary Summary,
    IReadOnlyList<ContractorBehaviorRow> Contractors,
    IReadOnlyList<RuleFailureRow> TopFailingRules,
    IReadOnlyList<DailyGateTrendPoint> DailyGateTrend);

/// <summary>
/// Stateless domain analytics engine computing customer contractor-behavior KPIs
/// and composite risk scores from <see cref="IGatePassReadStore"/> projections.
/// </summary>
public sealed class ContractorAnalyticsService(
    IGatePassReadStore readStore,
    ClearanceEvaluator clearanceEvaluator,
    PaymentClearanceEvaluator? paymentEvaluator = null,
    IEmergencyWaiverRequestStore? waiverStore = null)
{
    public async Task<TenantContractorAnalyticsReport> BuildReportAsync(
        string tenantId,
        int windowDays = 30,
        string? siteId = null,
        bool includeDetails = true,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var clampedDays = Math.Clamp(windowDays, 1, 365);
        var now = asOfUtc ?? DateTimeOffset.UtcNow;
        var windowStart = now.AddDays(-clampedDays);
        var normSite = string.IsNullOrWhiteSpace(siteId) ? null : siteId.Trim();

        var orgs = await readStore.GetContractorOrgsAsync(normTenant, ct).ConfigureAwait(false);
        var workers = await readStore.GetWorkersAsync(normTenant, null, ct).ConfigureAwait(false);
        var equipment = await readStore.GetEquipmentAsync(normTenant, null, ct).ConfigureAwait(false);
        var credentials = await readStore.GetCredentialsAsync(normTenant, null, null, ct).ConfigureAwait(false);
        var gateLogs = await readStore.GetGateLogsAsync(normTenant, normSite, null, null, null, 2000, ct).ConfigureAwait(false);
        var waivers = waiverStore is null
            ? []
            : await waiverStore.GetByTenantAsync(normTenant, ct: ct).ConfigureAwait(false);

        var activeWorkers = workers.Where(w => w.Status == SubjectStatus.Active).ToList();
        var activeEquipment = equipment.Where(e => e.Status != EquipmentStatus.Revoked).ToList();
        var (workerDecisionList, equipmentDecisionList) = await clearanceEvaluator
            .EvaluateBatchAsync(normTenant, activeWorkers, activeEquipment, contractorOrgFilter: null, siteId: normSite, asOfUtc: now, ct: ct)
            .ConfigureAwait(false);
        var workerDecisions = workerDecisionList
            .Where(d => Guid.TryParse(d.SubjectId, out _))
            .ToDictionary(d => Guid.Parse(d.SubjectId));
        var equipmentDecisions = equipmentDecisionList
            .Where(d => Guid.TryParse(d.SubjectId, out _))
            .ToDictionary(d => Guid.Parse(d.SubjectId));

        var apHoldByOrg = await EvaluateApHoldsAsync(normTenant, orgs, now, ct).ConfigureAwait(false);
        var windowLogs = gateLogs.Where(l => l.CheckedAtUtc >= windowStart && l.CheckedAtUtc <= now).ToList();
        var windowCreds = credentials.Where(c => c.UpdatedAtUtc >= windowStart && c.UpdatedAtUtc <= now).ToList();
        var windowWaivers = waivers.Where(w => w.RequestedAtUtc >= windowStart && w.RequestedAtUtc <= now).ToList();

        var rows = orgs.Select(org => BuildContractorRow(
            org, activeWorkers, activeEquipment, workerDecisions, equipmentDecisions,
            credentials, windowCreds, windowLogs, windowWaivers, apHoldByOrg, now))
            .OrderBy(r => r.CompositeRiskScore)
            .ThenBy(r => r.ContractorName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var summary = BuildSummary(
            orgs.Count, activeWorkers, activeEquipment, workerDecisions, equipmentDecisions,
            credentials, windowCreds, windowLogs, windowWaivers, apHoldByOrg, now);

        var failingRules = includeDetails ? BuildTopFailingRules(windowCreds) : [];
        var trend = includeDetails ? BuildDailyTrend(windowLogs, windowStart, now) : [];

        return new TenantContractorAnalyticsReport(
            normTenant,
            clampedDays,
            normSite,
            includeDetails,
            now,
            summary,
            includeDetails ? rows : [],
            failingRules,
            trend);
    }

    public static double ComputeCompositeRiskScore(
        double readinessPct,
        double firstPassApprovalPct,
        double gateDenialPct,
        double waiverDependencyPct,
        double equipmentPreUsePct)
    {
        var score = (0.35 * ClampPct(readinessPct))
            + (0.25 * ClampPct(firstPassApprovalPct))
            + (0.20 * (100.0 - ClampPct(gateDenialPct)))
            + (0.10 * (100.0 - ClampPct(waiverDependencyPct)))
            + (0.10 * ClampPct(equipmentPreUsePct));
        return Math.Round(Math.Clamp(score, 0.0, 100.0), 1);
    }

    public static string GradeFromScore(double score) => score switch
    {
        >= 85.0 => "A",
        >= 70.0 => "B",
        >= 50.0 => "C",
        _ => "D"
    };

    public static string ToCsv(TenantContractorAnalyticsReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ContractorOrgId,ContractorName,TaxId,Workers,Equipment,ReadinessPct,FirstPassApprovalPct,ReworkPct,GateDenials,GateDenialPct,Waivers,WaiverDependencyPct,EquipmentPreUsePct,ApOnHold,Expiring7d,CompositeRiskScore,RiskGrade");
        foreach (var r in report.Contractors)
        {
            sb.Append(EscapeCsv(r.ContractorOrgId)).Append(',')
              .Append(EscapeCsv(r.ContractorName)).Append(',')
              .Append(EscapeCsv(r.TaxId)).Append(',')
              .Append(r.WorkersCount.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.EquipmentCount.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.ReadinessPct.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
              .Append(r.FirstPassApprovalPct.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
              .Append(r.ReworkPct.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
              .Append(r.GateDenialsCount.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.GateDenialPct.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
              .Append(r.WaiverCount.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.WaiverDependencyPct.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
              .Append(r.EquipmentPreUsePct.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
              .Append(r.ApOnHold ? "true" : "false").Append(',')
              .Append(r.Expiring7dCount.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.CompositeRiskScore.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
              .AppendLine(EscapeCsv(r.RiskGrade));
        }
        return sb.ToString();
    }

    public static string EscapeCsv(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text = "'" + text;
        }
        if (text.IndexOfAny([',', '"', '\n', '\r']) >= 0)
        {
            return $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }
        return text;
    }

    private async Task<Dictionary<string, bool>> EvaluateApHoldsAsync(
        string tenantId,
        IReadOnlyList<ContractorOrgView> orgs,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (paymentEvaluator is null)
        {
            return result;
        }

        var period = ClearanceEvaluator.GetRequiredMonthlyPeriod(now);
        foreach (var org in orgs)
        {
            var clearance = await paymentEvaluator.EvaluateAsync(tenantId, org.ContractorOrgId, period, now, ct).ConfigureAwait(false);
            result[org.ContractorOrgId] = !clearance.IsPaymentCleared;
        }
        return result;
    }

    private static ContractorBehaviorRow BuildContractorRow(
        ContractorOrgView org,
        IReadOnlyList<WorkerView> activeWorkers,
        IReadOnlyList<EquipmentView> activeEquipment,
        IReadOnlyDictionary<Guid, ClearanceDecision> workerDecisions,
        IReadOnlyDictionary<Guid, ClearanceDecision> equipmentDecisions,
        IReadOnlyList<ComplianceCredentialView> allCreds,
        IReadOnlyList<ComplianceCredentialView> windowCreds,
        IReadOnlyList<GateLogEntryView> windowLogs,
        IReadOnlyList<EmergencyWaiverRequest> windowWaivers,
        IReadOnlyDictionary<string, bool> apHoldByOrg,
        DateTimeOffset now)
    {
        var orgWorkers = activeWorkers.Where(w => string.Equals(w.ContractorOrgId, org.ContractorOrgId, StringComparison.OrdinalIgnoreCase)).ToList();
        var orgEquip = activeEquipment.Where(e => string.Equals(e.ContractorOrgId, org.ContractorOrgId, StringComparison.OrdinalIgnoreCase)).ToList();
        var clearedCount = orgWorkers.Count(w => workerDecisions.TryGetValue(w.Id, out var d) && d.IsGranted)
            + orgEquip.Count(e => equipmentDecisions.TryGetValue(e.Id, out var d) && d.IsGranted);
        var subjectCount = orgWorkers.Count + orgEquip.Count;
        var readinessPct = Pct(clearedCount, subjectCount, defaultWhenZero: 100.0);

        var orgReviewed = windowCreds.Where(c => string.Equals(c.ContractorOrgId, org.ContractorOrgId, StringComparison.OrdinalIgnoreCase)
            && c.Status is CredentialStatus.Approved or CredentialStatus.Rejected).ToList();
        var approved = orgReviewed.Count(c => c.Status == CredentialStatus.Approved);
        var rejected = orgReviewed.Count(c => c.Status == CredentialStatus.Rejected);
        var firstPassPct = Pct(approved, approved + rejected, defaultWhenZero: 100.0);
        var reworkPct = Pct(rejected, approved + rejected, defaultWhenZero: 0.0);

        var orgEntries = windowLogs.Where(l => string.Equals(l.ContractorOrgId, org.ContractorOrgId, StringComparison.OrdinalIgnoreCase)
            && l.Direction == GateDirection.Entry).ToList();
        var denials = orgEntries.Count(l => !string.Equals(l.Outcome, "Allowed", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(l.Outcome, "Cleared", StringComparison.OrdinalIgnoreCase));
        var denialPct = Pct(denials, orgEntries.Count, defaultWhenZero: 0.0);

        var orgWaivers = windowWaivers.Count(w => string.Equals(w.ContractorOrgId, org.ContractorOrgId, StringComparison.OrdinalIgnoreCase));
        var waiverSubjects = orgWorkers.Count(w => workerDecisions.TryGetValue(w.Id, out var d) && d.UsedTemporaryWaiver)
            + orgEquip.Count(e => equipmentDecisions.TryGetValue(e.Id, out var d) && d.UsedTemporaryWaiver);
        var waiverCount = Math.Max(orgWaivers, waiverSubjects);
        var waiverPct = Pct(waiverSubjects, Math.Max(clearedCount, 1), defaultWhenZero: 0.0);

        var preUseOk = orgEquip.Count(e => e.LastPreUseCheckPassed == true && e.LastPreUseCheckUtc >= now.AddHours(-24));
        var preUsePct = Pct(preUseOk, orgEquip.Count, defaultWhenZero: 100.0);

        var expiring7d = allCreds.Count(c => string.Equals(c.ContractorOrgId, org.ContractorOrgId, StringComparison.OrdinalIgnoreCase)
            && c.Status == CredentialStatus.Approved && c.ExpiresAtUtc is { } exp && exp >= now && exp <= now.AddDays(7));

        var score = ComputeCompositeRiskScore(readinessPct, firstPassPct, denialPct, waiverPct, preUsePct);
        var apHold = apHoldByOrg.TryGetValue(org.ContractorOrgId, out var hold) && hold;

        return new ContractorBehaviorRow(
            org.ContractorOrgId, org.Name, org.TaxId, orgWorkers.Count, orgEquip.Count,
            readinessPct, firstPassPct, reworkPct, denials, denialPct,
            waiverCount, waiverPct, preUsePct, apHold, expiring7d, score, GradeFromScore(score));
    }

    private static ContractorAnalyticsSummary BuildSummary(
        int totalContractors,
        IReadOnlyList<WorkerView> activeWorkers,
        IReadOnlyList<EquipmentView> activeEquipment,
        IReadOnlyDictionary<Guid, ClearanceDecision> workerDecisions,
        IReadOnlyDictionary<Guid, ClearanceDecision> equipmentDecisions,
        IReadOnlyList<ComplianceCredentialView> allCreds,
        IReadOnlyList<ComplianceCredentialView> windowCreds,
        IReadOnlyList<GateLogEntryView> windowLogs,
        IReadOnlyList<EmergencyWaiverRequest> windowWaivers,
        IReadOnlyDictionary<string, bool> apHoldByOrg,
        DateTimeOffset now)
    {
        var cleared = activeWorkers.Count(w => workerDecisions.TryGetValue(w.Id, out var d) && d.IsGranted)
            + activeEquipment.Count(e => equipmentDecisions.TryGetValue(e.Id, out var d) && d.IsGranted);
        var totalSubjects = activeWorkers.Count + activeEquipment.Count;

        var reviewed = windowCreds.Where(c => c.Status is CredentialStatus.Approved or CredentialStatus.Rejected).ToList();
        var approved = reviewed.Count(c => c.Status == CredentialStatus.Approved);

        var entries = windowLogs.Where(l => l.Direction == GateDirection.Entry).ToList();
        var denials = entries.Count(l => !string.Equals(l.Outcome, "Allowed", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(l.Outcome, "Cleared", StringComparison.OrdinalIgnoreCase));
        var offline = windowLogs.Where(l => l.IsOfflineSync).ToList();
        var offlineDisc = offline.Count(l => l.HasDiscrepancy);

        var waiverCleared = activeWorkers.Count(w => workerDecisions.TryGetValue(w.Id, out var d) && d.UsedTemporaryWaiver)
            + activeEquipment.Count(e => equipmentDecisions.TryGetValue(e.Id, out var d) && d.UsedTemporaryWaiver);
        var preUseOk = activeEquipment.Count(e => e.LastPreUseCheckPassed == true && e.LastPreUseCheckUtc >= now.AddHours(-24));
        var apHoldCount = apHoldByOrg.Count(kv => kv.Value);

        var exp7 = allCreds.Count(c => c.Status == CredentialStatus.Approved && c.ExpiresAtUtc is { } e7 && e7 >= now && e7 <= now.AddDays(7));
        var exp14 = allCreds.Count(c => c.Status == CredentialStatus.Approved && c.ExpiresAtUtc is { } e14 && e14 >= now && e14 <= now.AddDays(14));
        var exp30 = allCreds.Count(c => c.Status == CredentialStatus.Approved && c.ExpiresAtUtc is { } e30 && e30 >= now && e30 <= now.AddDays(30));

        var reviewHours = reviewed
            .Select(c => Math.Max(0.0, (c.UpdatedAtUtc - c.IssuedAtUtc).TotalHours))
            .OrderBy(h => h)
            .ToList();

        return new ContractorAnalyticsSummary(
            totalContractors,
            activeWorkers.Count,
            activeEquipment.Count,
            Pct(cleared, totalSubjects, 100.0),
            Pct(approved, reviewed.Count, 100.0),
            Pct(denials, entries.Count, 0.0),
            Pct(Math.Max(waiverCleared, windowWaivers.Count > 0 ? waiverCleared : 0), Math.Max(cleared, 1), 0.0),
            Pct(offlineDisc, offline.Count, 0.0),
            Pct(preUseOk, activeEquipment.Count, 100.0),
            apHoldCount,
            Pct(apHoldCount, totalContractors, 0.0),
            exp7, exp14, exp30,
            Percentile(reviewHours, 0.50),
            Percentile(reviewHours, 0.95));
    }

    private static IReadOnlyList<RuleFailureRow> BuildTopFailingRules(IReadOnlyList<ComplianceCredentialView> windowCreds) =>
        windowCreds
            .Where(c => c.Status is CredentialStatus.Approved or CredentialStatus.Rejected)
            .GroupBy(c => c.RuleCode, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var total = g.Count();
                var rejected = g.Count(c => c.Status == CredentialStatus.Rejected);
                return new RuleFailureRow(g.Key, total, rejected, Pct(rejected, total, 0.0));
            })
            .Where(r => r.RejectedCount > 0)
            .OrderByDescending(r => r.RejectedCount)
            .ThenByDescending(r => r.ReworkPct)
            .Take(10)
            .ToList();

    private static IReadOnlyList<DailyGateTrendPoint> BuildDailyTrend(
        IReadOnlyList<GateLogEntryView> windowLogs,
        DateTimeOffset windowStart,
        DateTimeOffset now)
    {
        var byDate = windowLogs
            .Where(l => l.Direction == GateDirection.Entry)
            .GroupBy(l => DateOnly.FromDateTime(l.CheckedAtUtc.UtcDateTime))
            .ToDictionary(g => g.Key, g => g.ToList());

        var points = new List<DailyGateTrendPoint>();
        var startDay = DateOnly.FromDateTime(windowStart.UtcDateTime);
        var endDay = DateOnly.FromDateTime(now.UtcDateTime);
        for (var d = startDay; d <= endDay; d = d.AddDays(1))
        {
            if (byDate.TryGetValue(d, out var dayLogs))
            {
                var denied = dayLogs.Count(l => !string.Equals(l.Outcome, "Allowed", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(l.Outcome, "Cleared", StringComparison.OrdinalIgnoreCase));
                points.Add(new DailyGateTrendPoint(d, dayLogs.Count, denied));
            }
            else
            {
                points.Add(new DailyGateTrendPoint(d, 0, 0));
            }
        }
        return points;
    }

    private static double Pct(int num, int den, double defaultWhenZero) =>
        den <= 0 ? defaultWhenZero : Math.Round(100.0 * num / den, 1);

    private static double ClampPct(double value) => Math.Clamp(value, 0.0, 100.0);

    private static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0)
        {
            return 0.0;
        }
        var idx = (int)Math.Ceiling(p * sorted.Count) - 1;
        return Math.Round(sorted[Math.Clamp(idx, 0, sorted.Count - 1)], 1);
    }
}
