namespace Documenta.Domain.GatePass;

public sealed partial class ClearanceEvaluator
{
    public async Task<(IReadOnlyList<ClearanceDecision> WorkerDecisions, IReadOnlyList<ClearanceDecision> EquipmentDecisions)> EvaluateBatchAsync(
        string tenantId,
        IReadOnlyList<WorkerView> workers,
        IReadOnlyList<EquipmentView> equipment,
        string? contractorOrgFilter = null,
        string? siteId = null,
        DateTimeOffset? asOfUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workers);
        ArgumentNullException.ThrowIfNull(equipment);

        if (workers.Count == 0 && equipment.Count == 0)
        {
            return ([], []);
        }

        var now = asOfUtc ?? DateTimeOffset.UtcNow;

        var orgsTask = readStore.GetContractorOrgsAsync(tenantId, ct);
        var profilesTask = readStore.GetProfilesAsync(tenantId, ct);
        var credsTask = readStore.GetCredentialsAsync(tenantId, contractorOrgFilter, cancellationToken: ct);
        await Task.WhenAll(orgsTask, profilesTask, credsTask).ConfigureAwait(false);

        var orgs = await orgsTask.ConfigureAwait(false);
        var allProfiles = await profilesTask.ConfigureAwait(false);
        var creds = await credsTask.ConfigureAwait(false);

        var orgsByKey = new Dictionary<string, ContractorOrgView>(StringComparer.OrdinalIgnoreCase);
        foreach (var org in orgs)
        {
            orgsByKey[org.ContractorOrgId] = org;
        }

        var credsByOrg = new Dictionary<string, List<ComplianceCredentialView>>(StringComparer.OrdinalIgnoreCase);
        var credsBySubject = new Dictionary<(RuleSubjectScope Scope, string SubjectId), List<ComplianceCredentialView>>();

        foreach (var cred in creds)
        {
            if (cred.SubjectScope == RuleSubjectScope.ContractorOrg)
            {
                if (!credsByOrg.TryGetValue(cred.SubjectId, out var orgList))
                {
                    orgList = [];
                    credsByOrg[cred.SubjectId] = orgList;
                }

                orgList.Add(cred);
            }
            else
            {
                var key = (cred.SubjectScope, cred.SubjectId.ToUpperInvariant());
                if (!credsBySubject.TryGetValue(key, out var subList))
                {
                    subList = [];
                    credsBySubject[key] = subList;
                }

                subList.Add(cred);
            }
        }

        var workerDecisions = new List<ClearanceDecision>(workers.Count);
        foreach (var w in workers)
        {
            orgsByKey.TryGetValue(w.ContractorOrgId, out var org);
            var combinedCreds = CombineCredentials(credsByOrg, credsBySubject, w.ContractorOrgId, RuleSubjectScope.Worker, w.Id.ToString());
            workerDecisions.Add(EvaluateWithPreloadedData(
                tenantId,
                w.ContractorOrgId,
                RuleSubjectScope.Worker,
                w.Id.ToString(),
                w.FullName,
                w.BadgeVersion,
                w.Status == SubjectStatus.Active,
                $"Worker status is {w.Status}.",
                w.AssignedProfileCodes,
                w.Waivers,
                w.PolicyAcknowledgements ?? [],
                siteId,
                now,
                org,
                allProfiles,
                combinedCreds,
                activity: null));
        }

        var equipmentDecisions = new List<ClearanceDecision>(equipment.Count);
        foreach (var eq in equipment)
        {
            orgsByKey.TryGetValue(eq.ContractorOrgId, out var org);
            var combinedCreds = CombineCredentials(credsByOrg, credsBySubject, eq.ContractorOrgId, RuleSubjectScope.Equipment, eq.Id.ToString());
            equipmentDecisions.Add(EvaluateWithPreloadedData(
                tenantId,
                eq.ContractorOrgId,
                RuleSubjectScope.Equipment,
                eq.Id.ToString(),
                eq.Label,
                eq.BadgeVersion,
                eq.Status == EquipmentStatus.Operational,
                $"Equipment status is {eq.Status}.",
                eq.AssignedProfileCodes,
                eq.Waivers,
                [],
                siteId,
                now,
                org,
                allProfiles,
                combinedCreds,
                activity: null));
        }

        return (workerDecisions, equipmentDecisions);
    }

    private static List<ComplianceCredentialView> CombineCredentials(
        Dictionary<string, List<ComplianceCredentialView>> credsByOrg,
        Dictionary<(RuleSubjectScope Scope, string SubjectId), List<ComplianceCredentialView>> credsBySubject,
        string contractorOrgId,
        RuleSubjectScope scope,
        string subjectId)
    {
        credsByOrg.TryGetValue(contractorOrgId, out var orgList);
        credsBySubject.TryGetValue((scope, subjectId.ToUpperInvariant()), out var subList);

        var count = (orgList?.Count ?? 0) + (subList?.Count ?? 0);
        if (count == 0)
        {
            return [];
        }

        var combined = new List<ComplianceCredentialView>(count);
        if (orgList is not null)
        {
            combined.AddRange(orgList);
        }

        if (subList is not null)
        {
            combined.AddRange(subList);
        }

        return combined;
    }
}
