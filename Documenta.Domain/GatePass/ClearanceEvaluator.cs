using Documenta.Domain.Documents;
using Documenta.Domain.ReadModels;
using Documenta.Infrastructure.Observability;

namespace Documenta.Domain.GatePass;

public sealed record ClearanceDeficiency(
    string RuleCode,
    string RuleName,
    RuleSubjectScope Scope,
    string Reason);

public sealed record ClearanceWarning(
    string RuleCode,
    string RuleName,
    string Message,
    DateTimeOffset? ExpiresAtUtc);

public sealed record ClearanceDecision(
    bool IsGranted,
    ClearanceStatus Status,
    string TenantId,
    string ContractorOrgId,
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string SubjectLabel,
    int BadgeVersion,
    DateTimeOffset? ValidUntilUtc,
    bool UsedTemporaryWaiver,
    IReadOnlyList<ClearanceDeficiency> Deficiencies,
    IReadOnlyList<ClearanceWarning> Warnings,
    DateTimeOffset EvaluatedAtUtc);

public sealed partial class ClearanceEvaluator(IGatePassReadStore readStore, IDocumentReadStore? documentReadStore = null)
{
    public const string PolicyAcknowledgementRulePrefix = "POLICY-ACK:";

    public async Task<ClearanceDecision> EvaluateWorkerAsync(
        string tenantId,
        Guid workerId,
        string? siteId = null,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        var now = asOfUtc ?? DateTimeOffset.UtcNow;
        var worker = await readStore.GetWorkerByIdAsync(tenantId, workerId, ct).ConfigureAwait(false);
        if (worker is null)
        {
            return Denied(tenantId, "", RuleSubjectScope.Worker, workerId.ToString(), "Unknown Worker", 0, now,
                [new ClearanceDeficiency("WORKER-NOT-FOUND", "Worker Registration", RuleSubjectScope.Worker, "Worker is not registered in this tenant.")]);
        }

        return await EvaluateWorkerAsync(worker, siteId, now, ct).ConfigureAwait(false);
    }

    public Task<ClearanceDecision> EvaluateWorkerAsync(
        WorkerView worker,
        string? siteId = null,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(worker);
        var now = asOfUtc ?? DateTimeOffset.UtcNow;
        return EvaluateSubjectAsync(
            worker.TenantId,
            worker.ContractorOrgId,
            RuleSubjectScope.Worker,
            worker.Id.ToString(),
            worker.FullName,
            worker.BadgeVersion,
            isSubjectActive: worker.Status == SubjectStatus.Active,
            inactiveReason: $"Worker status is {worker.Status}.",
            worker.AssignedProfileCodes,
            worker.Waivers,
            worker.PolicyAcknowledgements ?? [],
            siteId,
            now,
            ct);
    }

    public async Task<ClearanceDecision> EvaluateEquipmentAsync(
        string tenantId,
        Guid equipmentId,
        string? siteId = null,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        var now = asOfUtc ?? DateTimeOffset.UtcNow;
        var equipment = await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct).ConfigureAwait(false);
        if (equipment is null)
        {
            return Denied(tenantId, "", RuleSubjectScope.Equipment, equipmentId.ToString(), "Unknown Equipment", 0, now,
                [new ClearanceDeficiency("EQUIP-NOT-FOUND", "Equipment Registration", RuleSubjectScope.Equipment, "Equipment is not registered in this tenant.")]);
        }

        return await EvaluateEquipmentAsync(equipment, siteId, now, ct).ConfigureAwait(false);
    }

    public Task<ClearanceDecision> EvaluateEquipmentAsync(
        EquipmentView equipment,
        string? siteId = null,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(equipment);
        var now = asOfUtc ?? DateTimeOffset.UtcNow;
        return EvaluateSubjectAsync(
            equipment.TenantId,
            equipment.ContractorOrgId,
            RuleSubjectScope.Equipment,
            equipment.Id.ToString(),
            equipment.Label,
            equipment.BadgeVersion,
            isSubjectActive: equipment.Status == EquipmentStatus.Operational,
            inactiveReason: $"Equipment status is {equipment.Status}.",
            equipment.AssignedProfileCodes,
            equipment.Waivers,
            [],
            siteId,
            now,
            ct);
    }

    private async Task<ClearanceDecision> EvaluateSubjectAsync(
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope subjectScope,
        string subjectId,
        string subjectLabel,
        int badgeVersion,
        bool isSubjectActive,
        string inactiveReason,
        IReadOnlyList<string> assignedProfileCodes,
        IReadOnlyList<TemporaryWaiver> waivers,
        IReadOnlyList<PolicyAcknowledgement> policyAcknowledgements,
        string? siteId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("gatepass.clearance.evaluate");
        activity?.SetTag("tenant.id", tenantId);
        activity?.SetTag("subject.scope", subjectScope.ToString());
        if (!string.IsNullOrWhiteSpace(siteId))
        {
            activity?.SetTag("site.id", siteId);
        }

        // Parallelize independent read lookups (org & profiles are cached; credentials use subject+org index).
        var orgTask = readStore.GetContractorOrgAsync(tenantId, contractorOrgId, ct);
        var profilesTask = readStore.GetProfilesAsync(tenantId, ct);
        var credentialsTask = readStore.GetCredentialsForSubjectAsync(tenantId, contractorOrgId, subjectScope, subjectId, ct);
        await Task.WhenAll(orgTask, profilesTask, credentialsTask).ConfigureAwait(false);

        return EvaluateWithPreloadedData(
            tenantId,
            contractorOrgId,
            subjectScope,
            subjectId,
            subjectLabel,
            badgeVersion,
            isSubjectActive,
            inactiveReason,
            assignedProfileCodes,
            waivers,
            policyAcknowledgements,
            siteId,
            now,
            await orgTask.ConfigureAwait(false),
            await profilesTask.ConfigureAwait(false),
            await credentialsTask.ConfigureAwait(false),
            activity);
    }

    private ClearanceDecision EvaluateWithPreloadedData(
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope subjectScope,
        string subjectId,
        string subjectLabel,
        int badgeVersion,
        bool isSubjectActive,
        string inactiveReason,
        IReadOnlyList<string> assignedProfileCodes,
        IReadOnlyList<TemporaryWaiver> waivers,
        IReadOnlyList<PolicyAcknowledgement> policyAcknowledgements,
        string? siteId,
        DateTimeOffset now,
        ContractorOrgView? org,
        IReadOnlyList<ComplianceProfileView> allProfiles,
        IReadOnlyList<ComplianceCredentialView> subjectAndOrgCredentials,
        System.Diagnostics.Activity? activity)
    {
        var deficiencies = new List<ClearanceDeficiency>();
        var warnings = new List<ClearanceWarning>();
        DateTimeOffset? validUntil = null;
        var usedWaiver = false;

        ValidateOrganizationAccess(org, tenantId, contractorOrgId, siteId, now, deficiencies, ref validUntil);

        if (!isSubjectActive)
        {
            deficiencies.Add(new ClearanceDeficiency("SUBJECT-INACTIVE", "Subject Status", subjectScope, inactiveReason));
        }

        var applicableRules = ResolveApplicableRules(allProfiles, assignedProfileCodes, subjectScope);

        foreach (var rule in applicableRules)
        {
            if (subjectScope == RuleSubjectScope.Worker
                && rule.RuleCode.StartsWith(PolicyAcknowledgementRulePrefix, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParse(rule.RuleCode[PolicyAcknowledgementRulePrefix.Length..].Trim(), out var policyDocId))
            {
                EvaluatePolicyAcknowledgementRule(
                    rule, policyDocId, policyAcknowledgements, waivers, now,
                    deficiencies, warnings, ref validUntil, ref usedWaiver);
                continue;
            }

            if (rule.Periodicity == RulePeriodicity.MonthlyRolling)
            {
                EvaluateMonthlyRollingRule(
                    rule, contractorOrgId, subjectId, subjectAndOrgCredentials, waivers, now,
                    deficiencies, warnings, ref validUntil, ref usedWaiver);
                continue;
            }

            EvaluateCredentialRule(
                rule, contractorOrgId, subjectId, subjectAndOrgCredentials, waivers, now,
                deficiencies, warnings, ref validUntil, ref usedWaiver);
        }

        return FinalizeDecision(
            tenantId, contractorOrgId, subjectScope, subjectId, subjectLabel, badgeVersion,
            validUntil, usedWaiver, deficiencies, warnings, now, activity);
    }

    private static void ValidateOrganizationAccess(
        ContractorOrgView? org,
        string tenantId,
        string contractorOrgId,
        string? siteId,
        DateTimeOffset now,
        List<ClearanceDeficiency> deficiencies,
        ref DateTimeOffset? validUntil)
    {
        if (org is null)
        {
            deficiencies.Add(new ClearanceDeficiency(
                "ORG-NOT-FOUND", "Contractor Authorization", RuleSubjectScope.ContractorOrg,
                $"Contractor organization '{contractorOrgId}' is not authorized for tenant '{tenantId}'."));
            return;
        }

        if (org.Status != SubjectStatus.Active)
        {
            deficiencies.Add(new ClearanceDeficiency(
                "ORG-INACTIVE", "Contractor Organization Status", RuleSubjectScope.ContractorOrg,
                $"Contractor organization '{org.Name}' is {org.Status}."));
        }

        if (org.ContractStartUtc is not null && now < org.ContractStartUtc.Value)
        {
            deficiencies.Add(new ClearanceDeficiency(
                "CONTRACT-NOT-STARTED", "Contract Window", RuleSubjectScope.ContractorOrg,
                $"Contract does not start until {org.ContractStartUtc.Value:yyyy-MM-dd}."));
        }

        if (org.ContractEndUtc is not null)
        {
            if (now >= org.ContractEndUtc.Value)
            {
                deficiencies.Add(new ClearanceDeficiency(
                    "CONTRACT-EXPIRED", "Contract Window", RuleSubjectScope.ContractorOrg,
                    $"Contract expired on {org.ContractEndUtc.Value:yyyy-MM-dd}."));
            }
            else
            {
                validUntil = MinDate(validUntil, org.ContractEndUtc.Value);
            }
        }

        if (!string.IsNullOrWhiteSpace(siteId)
            && org.AllowedSiteIds.Count > 0
            && !org.AllowedSiteIds.Contains(siteId, StringComparer.OrdinalIgnoreCase))
        {
            deficiencies.Add(new ClearanceDeficiency(
                "SITE-NOT-AUTHORIZED", "Site Access Scope", RuleSubjectScope.ContractorOrg,
                $"Contractor organization '{org.Name}' is not authorized to enter site '{siteId}'."));
        }
    }

    private static List<ComplianceRuleDefinition> ResolveApplicableRules(
        IReadOnlyList<ComplianceProfileView> allProfiles,
        IReadOnlyList<string> assignedProfileCodes,
        RuleSubjectScope subjectScope)
    {
        var assignedSet = new HashSet<string>(assignedProfileCodes, StringComparer.OrdinalIgnoreCase);
        return allProfiles
            .Where(p => assignedSet.Contains(p.Code))
            .SelectMany(p => p.Rules)
            .Where(r => r.Mandatory && (r.AppliesTo == RuleSubjectScope.ContractorOrg || r.AppliesTo == subjectScope))
            .GroupBy(r => (r.AppliesTo, r.RuleCode.ToUpperInvariant()))
            .Select(g => g.First())
            .ToList();
    }

    private void EvaluatePolicyAcknowledgementRule(
        ComplianceRuleDefinition rule,
        Guid policyDocId,
        IReadOnlyList<PolicyAcknowledgement> policyAcknowledgements,
        IReadOnlyList<TemporaryWaiver> waivers,
        DateTimeOffset now,
        List<ClearanceDeficiency> deficiencies,
        List<ClearanceWarning> warnings,
        ref DateTimeOffset? validUntil,
        ref bool usedWaiver)
    {
        var policyDoc = documentReadStore?.GetDocument(policyDocId);
        var ack = policyAcknowledgements.FirstOrDefault(a => a.PolicyDocumentId == policyDocId);
        var requiredVersion = policyDoc is not null && policyDoc.Status == DocumentStatus.Published
            ? policyDoc.Version
            : (int?)null;

        if (ack is not null && (requiredVersion is null || ack.PolicyVersion >= requiredVersion.Value))
        {
            return;
        }

        if (TryApplyActiveWaiver(rule, waivers, now, warnings, ref validUntil, ref usedWaiver))
        {
            return;
        }

        var policyReason = policyDoc is not null && ack is not null && requiredVersion is not null
            ? $"Host policy '{policyDoc.Title}' was updated to v{requiredVersion.Value}; worker acknowledged v{ack.PolicyVersion} and must re-acknowledge."
            : policyDoc is not null
                ? $"Worker has not acknowledged required Host policy '{policyDoc.Title}' (v{policyDoc.Version})."
                : $"Worker has not acknowledged required Host policy ({rule.DisplayName}).";

        deficiencies.Add(new ClearanceDeficiency(rule.RuleCode, rule.DisplayName, rule.AppliesTo, policyReason));
    }

    private static void EvaluateCredentialRule(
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
            .OrderByDescending(c => c.UpdatedAtUtc)
            .ToList();

        var validApproved = matching.FirstOrDefault(c =>
            c.Status == CredentialStatus.Approved
            && (!rule.RequiresExpiryDate || (c.ExpiresAtUtc is not null && c.ExpiresAtUtc.Value > now)));

        if (validApproved is not null)
        {
            if (validApproved.ExpiresAtUtc is not null)
            {
                validUntil = MinDate(validUntil, validApproved.ExpiresAtUtc.Value);
                if (rule.WarningDaysBeforeExpiry > 0
                    && validApproved.ExpiresAtUtc.Value <= now.AddDays(rule.WarningDaysBeforeExpiry))
                {
                    warnings.Add(new ClearanceWarning(
                        rule.RuleCode,
                        rule.DisplayName,
                        $"{rule.DisplayName} expires on {validApproved.ExpiresAtUtc.Value:yyyy-MM-dd}.",
                        validApproved.ExpiresAtUtc.Value));
                }
            }

            return;
        }

        if (TryApplyActiveWaiver(rule, waivers, now, warnings, ref validUntil, ref usedWaiver))
        {
            return;
        }

        deficiencies.Add(new ClearanceDeficiency(
            rule.RuleCode, rule.DisplayName, rule.AppliesTo, DescribeMissingOrInvalidReason(matching, rule, now)));
    }

    private static bool TryApplyActiveWaiver(
        ComplianceRuleDefinition rule,
        IReadOnlyList<TemporaryWaiver> waivers,
        DateTimeOffset now,
        List<ClearanceWarning> warnings,
        ref DateTimeOffset? validUntil,
        ref bool usedWaiver)
    {
        var activeWaiver = waivers.FirstOrDefault(w =>
            string.Equals(w.RuleCode, rule.RuleCode, StringComparison.OrdinalIgnoreCase)
            && w.ExpiresAtUtc > now);

        if (activeWaiver is null)
        {
            return false;
        }

        usedWaiver = true;
        validUntil = MinDate(validUntil, activeWaiver.ExpiresAtUtc);
        warnings.Add(new ClearanceWarning(
            rule.RuleCode,
            rule.DisplayName,
            $"Temporary waiver granted by {activeWaiver.GrantedByDisplayName} until {activeWaiver.ExpiresAtUtc:yyyy-MM-dd HH:mm} UTC: {activeWaiver.Justification}",
            activeWaiver.ExpiresAtUtc));
        return true;
    }

    private static ClearanceDecision FinalizeDecision(
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope subjectScope,
        string subjectId,
        string subjectLabel,
        int badgeVersion,
        DateTimeOffset? validUntil,
        bool usedWaiver,
        List<ClearanceDeficiency> deficiencies,
        List<ClearanceWarning> warnings,
        DateTimeOffset now,
        System.Diagnostics.Activity? activity)
    {
        if (deficiencies.Count > 0)
        {
            activity?.SetTag("clearance.status", ClearanceStatus.Denied.ToString());
            activity?.SetTag("clearance.granted", false);
            activity?.SetTag("clearance.deficiencies", deficiencies.Count);
            DocumentaTelemetry.ClearanceEvaluations.Add(
                1,
                new KeyValuePair<string, object?>("tenant_id", tenantId),
                new KeyValuePair<string, object?>("subject_scope", subjectScope.ToString()),
                new KeyValuePair<string, object?>("status", ClearanceStatus.Denied.ToString()));
            return Denied(tenantId, contractorOrgId, subjectScope, subjectId, subjectLabel, badgeVersion, now, deficiencies);
        }

        var status = warnings.Count > 0 ? ClearanceStatus.ExpiringSoon : ClearanceStatus.Cleared;
        activity?.SetTag("clearance.status", status.ToString());
        activity?.SetTag("clearance.granted", true);
        activity?.SetTag("waiver.used", usedWaiver);
        DocumentaTelemetry.ClearanceEvaluations.Add(
            1,
            new KeyValuePair<string, object?>("tenant_id", tenantId),
            new KeyValuePair<string, object?>("subject_scope", subjectScope.ToString()),
            new KeyValuePair<string, object?>("status", status.ToString()));
        return new ClearanceDecision(
            IsGranted: true,
            Status: status,
            TenantId: tenantId,
            ContractorOrgId: contractorOrgId,
            SubjectScope: subjectScope,
            SubjectId: subjectId,
            SubjectLabel: subjectLabel,
            BadgeVersion: badgeVersion,
            ValidUntilUtc: validUntil,
            UsedTemporaryWaiver: usedWaiver,
            Deficiencies: [],
            Warnings: warnings,
            EvaluatedAtUtc: now);
    }

    private static string DescribeMissingOrInvalidReason(
        IReadOnlyList<ComplianceCredentialView> matching,
        ComplianceRuleDefinition rule,
        DateTimeOffset now)
    {
        if (matching.Count == 0)
        {
            return $"Missing required document: {rule.DisplayName}.";
        }

        var expiredApproved = matching.FirstOrDefault(c =>
            c.Status == CredentialStatus.Approved && c.ExpiresAtUtc is not null && c.ExpiresAtUtc.Value <= now);
        if (expiredApproved is not null)
        {
            return $"{rule.DisplayName} expired on {expiredApproved.ExpiresAtUtc!.Value:yyyy-MM-dd}.";
        }

        var latest = matching[0];
        return latest.Status switch
        {
            CredentialStatus.Submitted => $"{rule.DisplayName} is pending compliance review.",
            CredentialStatus.Rejected => $"{rule.DisplayName} was rejected: {latest.ReviewNotes}",
            CredentialStatus.Revoked => $"{rule.DisplayName} was revoked: {latest.ReviewNotes}",
            _ => $"{rule.DisplayName} does not meet validity requirements."
        };
    }

    private static DateTimeOffset? MinDate(DateTimeOffset? current, DateTimeOffset candidate) =>
        current is null || candidate < current.Value ? candidate : current;

    private static ClearanceDecision Denied(
        string tenantId,
        string contractorOrgId,
        RuleSubjectScope scope,
        string subjectId,
        string subjectLabel,
        int badgeVersion,
        DateTimeOffset now,
        IReadOnlyList<ClearanceDeficiency> deficiencies) =>
        new(
            IsGranted: false,
            Status: ClearanceStatus.Denied,
            TenantId: tenantId,
            ContractorOrgId: contractorOrgId,
            SubjectScope: scope,
            SubjectId: subjectId,
            SubjectLabel: subjectLabel,
            BadgeVersion: badgeVersion,
            ValidUntilUtc: null,
            UsedTemporaryWaiver: false,
            Deficiencies: deficiencies,
            Warnings: [],
            EvaluatedAtUtc: now);
}
