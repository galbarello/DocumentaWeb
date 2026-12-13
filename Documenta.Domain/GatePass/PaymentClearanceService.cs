using Documenta.Infrastructure.Normalization;

namespace Documenta.Domain.GatePass;

public sealed record PaymentClearanceRuleStatus(
    string RuleCode,
    string DisplayName,
    RulePeriodicity Periodicity,
    bool Satisfied,
    Guid? CredentialId,
    string? BillingPeriod,
    DateTimeOffset? ExpiresAtUtc,
    string Message);

public sealed record PaymentClearanceDecision(
    string TenantId,
    string ContractorOrgId,
    string ContractorName,
    string BillingPeriod,
    bool IsPaymentCleared,
    string Status, // "CLEARED" | "HOLD"
    IReadOnlyList<PaymentClearanceRuleStatus> Rules,
    IReadOnlyList<string> BlockingReasons,
    DateTimeOffset EvaluatedAtUtc);

/// <summary>
/// Evaluates whether a contractor organization's monthly & statutory company-level compliance
/// (e.g., Chile F30/F30-1, Argentina F.931/ART, Mexico REPSE/32-D, Colombia PILA, Brazil CND/FGTS)
/// clears monthly invoice payment release or requires an AP payment hold.
/// </summary>
public sealed class PaymentClearanceEvaluator(IGatePassReadStore readStore)
{
    public async Task<PaymentClearanceDecision> EvaluateAsync(
        string tenantId,
        string contractorOrgId,
        string? billingPeriod = null,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        var now = asOfUtc ?? DateTimeOffset.UtcNow;
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normOrg = SlugNormalizer.Normalize(contractorOrgId);
        var targetPeriod = string.IsNullOrWhiteSpace(billingPeriod)
            ? ClearanceEvaluator.GetRequiredMonthlyPeriod(now)
            : billingPeriod.Trim();

        var orgTask = readStore.GetContractorOrgAsync(normTenant, normOrg, ct);
        var profilesTask = readStore.GetProfilesAsync(normTenant, ct);
        var workersTask = readStore.GetWorkersAsync(normTenant, normOrg, ct);
        var equipTask = readStore.GetEquipmentAsync(normTenant, normOrg, ct);
        var credsTask = readStore.GetCredentialsAsync(normTenant, normOrg, cancellationToken: ct);
        await Task.WhenAll(orgTask, profilesTask, workersTask, equipTask, credsTask).ConfigureAwait(false);

        var org = await orgTask.ConfigureAwait(false);
        var profiles = await profilesTask.ConfigureAwait(false);
        var workers = await workersTask.ConfigureAwait(false);
        var equipment = await equipTask.ConfigureAwait(false);
        var creds = await credsTask.ConfigureAwait(false);

        if (org is null)
        {
            return new PaymentClearanceDecision(
                normTenant, normOrg, "Unknown Contractor", targetPeriod,
                IsPaymentCleared: false, Status: "HOLD", Rules: [],
                BlockingReasons: [$"Contractor organization '{contractorOrgId}' is not registered in tenant '{normTenant}'."],
                EvaluatedAtUtc: now);
        }

        var assignedCodes = workers.SelectMany(w => w.AssignedProfileCodes)
            .Concat(equipment.SelectMany(e => e.AssignedProfileCodes))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // If org has no workers/equipment assigned yet, evaluate all tenant profiles that define company-level rules
        var activeProfiles = assignedCodes.Count > 0
            ? profiles.Where(p => assignedCodes.Contains(p.Code)).ToList()
            : profiles.ToList();

        var orgRules = activeProfiles
            .SelectMany(p => p.Rules)
            .Where(r => r.Mandatory && r.AppliesTo == RuleSubjectScope.ContractorOrg)
            .GroupBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ruleStatuses = new List<PaymentClearanceRuleStatus>(orgRules.Count);
        var blocking = new List<string>();

        if (org.Status != SubjectStatus.Active)
        {
            blocking.Add($"Contractor organization '{org.Name}' status is {org.Status}.");
        }

        foreach (var rule in orgRules)
        {
            var status = EvaluateOrgRuleForPeriod(rule, normOrg, targetPeriod, creds, now);
            ruleStatuses.Add(status);
            if (!status.Satisfied)
            {
                blocking.Add(status.Message);
            }
        }

        var cleared = blocking.Count == 0;
        return new PaymentClearanceDecision(
            normTenant,
            normOrg,
            org.Name,
            targetPeriod,
            IsPaymentCleared: cleared,
            Status: cleared ? "CLEARED" : "HOLD",
            Rules: ruleStatuses,
            BlockingReasons: blocking,
            EvaluatedAtUtc: now);
    }

    private static PaymentClearanceRuleStatus EvaluateOrgRuleForPeriod(
        ComplianceRuleDefinition rule,
        string normOrg,
        string targetPeriod,
        IReadOnlyList<ComplianceCredentialView> creds,
        DateTimeOffset now)
    {
        var matching = creds
            .Where(c => c.SubjectScope == RuleSubjectScope.ContractorOrg
                && string.Equals(c.SubjectId, normOrg, StringComparison.OrdinalIgnoreCase)
                && string.Equals(c.RuleCode, rule.RuleCode, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => ClearanceEvaluator.ResolveCredentialPeriod(c), StringComparer.Ordinal)
            .ThenByDescending(c => c.UpdatedAtUtc)
            .ToList();

        if (rule.Periodicity == RulePeriodicity.MonthlyRolling)
        {
            var approvedForPeriod = matching.FirstOrDefault(c =>
                c.Status == CredentialStatus.Approved
                && string.CompareOrdinal(ClearanceEvaluator.ResolveCredentialPeriod(c), targetPeriod) >= 0);

            if (approvedForPeriod is not null)
            {
                var p = ClearanceEvaluator.ResolveCredentialPeriod(approvedForPeriod);
                return new PaymentClearanceRuleStatus(
                    rule.RuleCode, rule.DisplayName, rule.Periodicity, true,
                    approvedForPeriod.Id, p, approvedForPeriod.ExpiresAtUtc,
                    $"Approved for billing period {p}.");
            }

            return new PaymentClearanceRuleStatus(
                rule.RuleCode, rule.DisplayName, rule.Periodicity, false,
                matching.FirstOrDefault()?.Id, null, null,
                $"Missing approved {rule.DisplayName} for billing period {targetPeriod}.");
        }

        var validAnnual = matching.FirstOrDefault(c =>
            c.Status == CredentialStatus.Approved
            && (!rule.RequiresExpiryDate || (c.ExpiresAtUtc is not null && c.ExpiresAtUtc.Value > now)));

        if (validAnnual is not null)
        {
            return new PaymentClearanceRuleStatus(
                rule.RuleCode, rule.DisplayName, rule.Periodicity, true,
                validAnnual.Id, validAnnual.BillingPeriod, validAnnual.ExpiresAtUtc,
                "Active approved certificate on file.");
        }

        return new PaymentClearanceRuleStatus(
            rule.RuleCode, rule.DisplayName, rule.Periodicity, false,
            matching.FirstOrDefault()?.Id, null, matching.FirstOrDefault()?.ExpiresAtUtc,
            $"Missing or expired statutory document: {rule.DisplayName}.");
    }
}
