using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Infrastructure.Observability;

namespace Documenta.Domain.GatePass;

public sealed class ExpiryAlertEvaluator(IGatePassReadStore readStore, IExpiryAlertStore alertStore)
{
    public static ExpiryAlertBucket? ClassifyBucket(DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc)
    {
        var remaining = expiresAtUtc - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            return ExpiryAlertBucket.Expired;
        }

        if (remaining <= TimeSpan.FromDays(1))
        {
            return ExpiryAlertBucket.Days1;
        }

        if (remaining <= TimeSpan.FromDays(7))
        {
            return ExpiryAlertBucket.Days7;
        }

        if (remaining <= TimeSpan.FromDays(14))
        {
            return ExpiryAlertBucket.Days14;
        }

        if (remaining <= TimeSpan.FromDays(30))
        {
            return ExpiryAlertBucket.Days30;
        }

        return null;
    }

    public static string BuildAlertKey(
        string tenantId,
        RuleSubjectScope scope,
        string subjectId,
        string ruleCode,
        ExpiryAlertBucket bucket) =>
        $"{SlugNormalizer.Normalize(tenantId)}:{scope}:{SlugNormalizer.Normalize(subjectId)}:{ruleCode.Trim().ToUpperInvariant()}:{bucket}";

    public async Task<ExpiryAlertSweepResult> SweepTenantAsync(
        string tenantId,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        var normTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        var now = asOfUtc ?? DateTimeOffset.UtcNow;

        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("gatepass.expiry.sweep");
        activity?.SetTag("tenant.id", normTenant);

        var orgs = await readStore.GetContractorOrgsAsync(normTenant, ct).ConfigureAwait(false);
        var workers = await readStore.GetWorkersAsync(normTenant, cancellationToken: ct).ConfigureAwait(false);
        var equipment = await readStore.GetEquipmentAsync(normTenant, cancellationToken: ct).ConfigureAwait(false);
        var approvedCreds = await readStore.GetCredentialsAsync(normTenant, status: CredentialStatus.Approved, cancellationToken: ct).ConfigureAwait(false);

        var orgLabels = orgs
            .GroupBy(o => o.ContractorOrgId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.UpdatedAtUtc).First().Name, StringComparer.OrdinalIgnoreCase);
        var workerLabels = workers.ToDictionary(w => w.Id.ToString(), w => w.FullName, StringComparer.OrdinalIgnoreCase);
        var equipLabels = equipment.ToDictionary(e => e.Id.ToString(), e => e.Label, StringComparer.OrdinalIgnoreCase);

        var activeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newCount = 0;

        newCount += await SweepCredentialsAsync(normTenant, approvedCreds, orgLabels, workerLabels, equipLabels, now, activeKeys, ct).ConfigureAwait(false);
        newCount += await SweepContractWindowsAsync(normTenant, orgs, now, activeKeys, ct).ConfigureAwait(false);
        newCount += await SweepWaiversAsync(normTenant, workers, equipment, now, activeKeys, ct).ConfigureAwait(false);

        var resolvedCount = await alertStore.RemoveInactiveForTenantAsync(normTenant, activeKeys, ct).ConfigureAwait(false);
        activity?.SetTag("alerts.active", activeKeys.Count);
        activity?.SetTag("alerts.new", newCount);
        activity?.SetTag("alerts.resolved", resolvedCount);
        DocumentaTelemetry.ExpiryAlertsSweepActive.Record(
            activeKeys.Count,
            new KeyValuePair<string, object?>("tenant_id", normTenant));
        return new ExpiryAlertSweepResult(normTenant, now, activeKeys.Count, newCount, resolvedCount);
    }

    private async Task<int> SweepCredentialsAsync(
        string normTenant,
        IReadOnlyList<ComplianceCredentialView> approvedCreds,
        Dictionary<string, string> orgLabels,
        Dictionary<string, string> workerLabels,
        Dictionary<string, string> equipLabels,
        DateTimeOffset now,
        HashSet<string> activeKeys,
        CancellationToken ct)
    {
        var newCount = 0;
        var latestPerSubjectRule = approvedCreds
            .Where(c => c.ExpiresAtUtc is not null)
            .GroupBy(c => (c.SubjectScope, SubjectId: c.SubjectId.ToLowerInvariant(), RuleCode: c.RuleCode.ToUpperInvariant()))
            .Select(g => g.OrderByDescending(c => c.ExpiresAtUtc!.Value).ThenByDescending(c => c.UpdatedAtUtc).First());

        foreach (var cred in latestPerSubjectRule)
        {
            var bucket = ClassifyBucket(cred.ExpiresAtUtc!.Value, now);
            if (bucket is null)
            {
                continue;
            }

            var label = cred.SubjectScope switch
            {
                RuleSubjectScope.ContractorOrg => orgLabels.GetValueOrDefault(cred.SubjectId, cred.ContractorOrgId),
                RuleSubjectScope.Worker => workerLabels.GetValueOrDefault(cred.SubjectId, cred.SubjectId),
                RuleSubjectScope.Equipment => equipLabels.GetValueOrDefault(cred.SubjectId, cred.SubjectId),
                _ => cred.SubjectId
            };

            if (await UpsertAlertAsync(normTenant, cred.ContractorOrgId, cred.SubjectScope, cred.SubjectId, label, cred.RuleCode, cred.ExpiresAtUtc.Value, bucket.Value, now, activeKeys, ct).ConfigureAwait(false))
            {
                newCount++;
            }
        }

        return newCount;
    }

    private async Task<int> SweepContractWindowsAsync(
        string normTenant,
        IReadOnlyList<ContractorOrgView> orgs,
        DateTimeOffset now,
        HashSet<string> activeKeys,
        CancellationToken ct)
    {
        var newCount = 0;
        foreach (var org in orgs
            .GroupBy(o => o.ContractorOrgId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.UpdatedAtUtc).First())
            .Where(o => o.Status == SubjectStatus.Active && o.ContractEndUtc is not null))
        {
            var bucket = ClassifyBucket(org.ContractEndUtc!.Value, now);
            if (bucket is not null
                && await UpsertAlertAsync(normTenant, org.ContractorOrgId, RuleSubjectScope.ContractorOrg, org.ContractorOrgId, org.Name, "CONTRACT-WINDOW", org.ContractEndUtc.Value, bucket.Value, now, activeKeys, ct).ConfigureAwait(false))
            {
                newCount++;
            }
        }

        return newCount;
    }

    private async Task<int> SweepWaiversAsync(
        string normTenant,
        IReadOnlyList<WorkerView> workers,
        IReadOnlyList<EquipmentView> equipment,
        DateTimeOffset now,
        HashSet<string> activeKeys,
        CancellationToken ct)
    {
        var newCount = 0;
        foreach (var worker in workers.Where(w => w.Status == SubjectStatus.Active))
        {
            foreach (var waiver in worker.Waivers)
            {
                var bucket = ClassifyBucket(waiver.ExpiresAtUtc, now);
                if (bucket is not null && bucket != ExpiryAlertBucket.Expired
                    && await UpsertAlertAsync(normTenant, worker.ContractorOrgId, RuleSubjectScope.Worker, worker.Id.ToString(), worker.FullName, $"WAIVER:{waiver.RuleCode}", waiver.ExpiresAtUtc, bucket.Value, now, activeKeys, ct).ConfigureAwait(false))
                {
                    newCount++;
                }
            }
        }

        foreach (var eq in equipment.Where(e => e.Status == EquipmentStatus.Operational))
        {
            foreach (var waiver in eq.Waivers)
            {
                var bucket = ClassifyBucket(waiver.ExpiresAtUtc, now);
                if (bucket is not null && bucket != ExpiryAlertBucket.Expired
                    && await UpsertAlertAsync(normTenant, eq.ContractorOrgId, RuleSubjectScope.Equipment, eq.Id.ToString(), eq.Label, $"WAIVER:{waiver.RuleCode}", waiver.ExpiresAtUtc, bucket.Value, now, activeKeys, ct).ConfigureAwait(false))
                {
                    newCount++;
                }
            }
        }

        return newCount;
    }

    public async Task<ExpiryAlertRecord> AcknowledgeAsync(
        string tenantId,
        Guid alertId,
        TenantActorContext actor,
        CancellationToken ct = default)
    {
        var normTenant = TenantSigningKeyHelpers.NormalizeAndValidateTenantId(tenantId);
        TenantAuthorizationGuard.EnsureTenantAccess(actor, normTenant);

        var alert = await alertStore.GetAlertByIdAsync(normTenant, alertId, ct).ConfigureAwait(false);
        if (alert is null)
        {
            throw DomainError.Named("alert-not-found", "Expiry alert '{0}' was not found in tenant '{1}'.", alertId, normTenant);
        }

        var canAcknowledge = actor.CanManageHostTenant(normTenant)
            || actor.CanReviewCompliance(normTenant)
            || actor.CanManageContractorOrg(normTenant, alert.ContractorOrgId);

        if (!canAcknowledge)
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' is not authorized to acknowledge expiry alert '{1}'.",
                actor.ActorId,
                alertId);
        }

        var updated = await alertStore.AcknowledgeAsync(normTenant, alertId, actor.ActorId, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
        return updated ?? alert;
    }

    private async Task<bool> UpsertAlertAsync(
        string normTenant,
        string contractorOrgId,
        RuleSubjectScope scope,
        string subjectId,
        string subjectLabel,
        string ruleCode,
        DateTimeOffset expiresAtUtc,
        ExpiryAlertBucket bucket,
        DateTimeOffset now,
        HashSet<string> activeKeys,
        CancellationToken ct)
    {
        var key = BuildAlertKey(normTenant, scope, subjectId, ruleCode, bucket);
        activeKeys.Add(key);

        var daysRemaining = (int)Math.Ceiling((expiresAtUtc - now).TotalDays);
        if (expiresAtUtc <= now)
        {
            daysRemaining = (int)Math.Floor((expiresAtUtc - now).TotalDays);
        }

        var candidate = new ExpiryAlertRecord(
            Id: Guid.NewGuid(),
            AlertKey: key,
            TenantId: normTenant,
            ContractorOrgId: SlugNormalizer.Normalize(contractorOrgId),
            SubjectScope: scope,
            SubjectId: subjectId,
            SubjectLabel: subjectLabel,
            RuleCode: ruleCode.Trim().ToUpperInvariant(),
            ExpiresAtUtc: expiresAtUtc,
            DaysRemaining: daysRemaining,
            Bucket: bucket,
            FirstDetectedAtUtc: now,
            LastEvaluatedAtUtc: now);

        return await alertStore.UpsertActiveAsync(candidate, ct).ConfigureAwait(false);
    }
}
