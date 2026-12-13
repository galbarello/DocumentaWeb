using System.Globalization;

namespace Documenta.Domain.GatePass;

public sealed partial class ClearanceEvaluator
{
    public static string FormatBillingPeriod(DateTimeOffset utcDate) =>
        utcDate.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static string GetRequiredMonthlyPeriod(DateTimeOffset asOfUtc) =>
        FormatBillingPeriod(asOfUtc.AddMonths(-1));

    private static void EvaluateMonthlyRollingRule(
        ComplianceRuleDefinition rule,
        string contractorOrgId,
        string subjectId,
        IReadOnlyList<ComplianceCredentialView> allCredentials,
        IReadOnlyList<TemporaryWaiver> waivers,
        DateTimeOffset now,
        List<ClearanceDeficiency> deficiencies,
        List<ClearanceWarning> warnings,
        ref DateTimeOffset? validUntil,
        ref bool usedWaiver)
    {
        var expectedSubjectId = rule.AppliesTo == RuleSubjectScope.ContractorOrg ? contractorOrgId : subjectId;
        var matching = allCredentials
            .Where(c => c.SubjectScope == rule.AppliesTo
                && string.Equals(c.SubjectId, expectedSubjectId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(c.RuleCode, rule.RuleCode, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => ResolveCredentialPeriod(c), StringComparer.Ordinal)
            .ThenByDescending(c => c.UpdatedAtUtc)
            .ToList();

        var requiredPeriod = GetRequiredMonthlyPeriod(now);
        var priorAllowedPeriod = FormatBillingPeriod(now.AddMonths(-2));
        var dueDay = Math.Clamp(rule.DueDayOfMonth, 1, 28);
        var dueDateUtc = new DateTimeOffset(now.Year, now.Month, dueDay, 23, 59, 59, TimeSpan.Zero);
        var cutoffUtc = dueDateUtc.AddDays(Math.Clamp(rule.GraceDays, 0, 31));

        var approvedCurrent = matching.FirstOrDefault(c =>
            c.Status == CredentialStatus.Approved
            && string.CompareOrdinal(ResolveCredentialPeriod(c), requiredPeriod) >= 0);

        if (approvedCurrent is not null)
        {
            var nextDueDate = new DateTimeOffset(now.AddMonths(1).Year, now.AddMonths(1).Month, dueDay, 23, 59, 59, TimeSpan.Zero);
            var nextCutoff = nextDueDate.AddDays(Math.Clamp(rule.GraceDays, 0, 31));
            validUntil = MinDate(validUntil, nextCutoff);
            return;
        }

        // Still inside due window or grace period for `requiredPeriod`, and previous month (`priorAllowedPeriod`) is approved
        var approvedPrior = matching.FirstOrDefault(c =>
            c.Status == CredentialStatus.Approved
            && string.CompareOrdinal(ResolveCredentialPeriod(c), priorAllowedPeriod) >= 0);

        if (approvedPrior is not null && now <= cutoffUtc)
        {
            validUntil = MinDate(validUntil, cutoffUtc);
            var msg = now <= dueDateUtc
                ? $"{rule.DisplayName} for period {requiredPeriod} is due by {dueDateUtc:yyyy-MM-dd}."
                : $"{rule.DisplayName} for period {requiredPeriod} is in grace period until {cutoffUtc:yyyy-MM-dd}.";
            warnings.Add(new ClearanceWarning(rule.RuleCode, rule.DisplayName, msg, cutoffUtc));
            return;
        }

        if (TryApplyActiveWaiver(rule, waivers, now, warnings, ref validUntil, ref usedWaiver))
        {
            return;
        }

        var reason = matching.Count == 0
            ? $"Missing monthly certificate: {rule.DisplayName} for period {requiredPeriod}."
            : matching[0].Status == CredentialStatus.Submitted
                ? $"{rule.DisplayName} for period {requiredPeriod} is pending compliance review."
                : $"{rule.DisplayName} for period {requiredPeriod} is overdue (cutoff {cutoffUtc:yyyy-MM-dd}).";

        deficiencies.Add(new ClearanceDeficiency(rule.RuleCode, rule.DisplayName, rule.AppliesTo, reason));
    }

    internal static string ResolveCredentialPeriod(ComplianceCredentialView credential) =>
        !string.IsNullOrWhiteSpace(credential.BillingPeriod)
            ? credential.BillingPeriod.Trim()
            : FormatBillingPeriod(credential.IssuedAtUtc);
}
