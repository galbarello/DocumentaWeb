using Documenta.Infrastructure.Normalization;

namespace Documenta.Domain.GatePass;

public sealed partial class InMemoryGatePassReadStore
{
    public Task ApplyEventAsync(GatePassEvent @event, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(@event);

        lock (_lock)
        {
            if (ApplyProfileOrOrgEvent(@event)
                || ApplyWorkerEvent(@event)
                || ApplyEquipmentEvent(@event)
                || ApplyCredentialEvent(@event))
            {
                // Handled by domain-specific projection helper.
            }
            else if (@event is GateAccessCheckedEvent gateEvent)
            {
                ApplyGateAccessChecked(gateEvent);
            }
        }

        Changed?.Invoke();
        return Task.CompletedTask;
    }

    private bool ApplyProfileOrOrgEvent(GatePassEvent @event)
    {
        switch (@event)
        {
            case ComplianceProfileCreatedEvent e:
                _profiles[e.ProfileId] = new ComplianceProfileView(
                    e.ProfileId, e.TenantId, e.Code, e.Name, e.Description, [], e.Version, e.OccurredAtUtc);
                return true;

            case ComplianceRuleAddedEvent e when _profiles.TryGetValue(e.ProfileId, out var p):
                var updatedRules = p.Rules
                    .Where(r => !string.Equals(r.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase))
                    .Append(new ComplianceRuleDefinition(
                        e.RuleCode, e.DisplayName, e.AppliesTo, e.RequiresExpiryDate, e.WarningDaysBeforeExpiry, e.Mandatory,
                        e.Periodicity, e.DueDayOfMonth, e.GraceDays))
                    .OrderBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _profiles[e.ProfileId] = p with { Rules = updatedRules, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            case ComplianceRuleRemovedEvent e when _profiles.TryGetValue(e.ProfileId, out var p):
                var remaining = p.Rules
                    .Where(r => !string.Equals(r.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                _profiles[e.ProfileId] = p with { Rules = remaining, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            case ContractorOrgRegisteredEvent e:
                _orgs[e.ContractorOrgAggregateId] = new ContractorOrgView(
                    e.ContractorOrgAggregateId, e.TenantId, e.ContractorOrgId, e.Name, e.TaxId,
                    e.IsIndependent, SubjectStatus.Active, e.AllowedSiteIds, e.ContractStartUtc, e.ContractEndUtc,
                    e.Version, e.OccurredAtUtc);
                return true;

            case ContractorOrgStatusChangedEvent e when _orgs.TryGetValue(e.ContractorOrgAggregateId, out var org):
                _orgs[e.ContractorOrgAggregateId] = org with { Status = e.Status, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            default:
                return false;
        }
    }

    private bool ApplyWorkerEvent(GatePassEvent @event)
    {
        switch (@event)
        {
            case WorkerRegisteredEvent e:
                _workers[e.WorkerId] = new WorkerView(
                    e.WorkerId, e.TenantId, e.ContractorOrgId, e.FullName, e.DocumentNumber, e.PhotoStorageKey,
                    SubjectStatus.Active, 1, e.AssignedProfileCodes, [], e.Version, e.OccurredAtUtc);
                return true;

            case WorkerProfilesAssignedEvent e when _workers.TryGetValue(e.WorkerId, out var w):
                _workers[e.WorkerId] = w with { AssignedProfileCodes = e.AssignedProfileCodes, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            case WorkerStatusChangedEvent e when _workers.TryGetValue(e.WorkerId, out var w):
                _workers[e.WorkerId] = w with { Status = e.Status, BadgeVersion = e.BadgeVersion, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            case WorkerWaiverGrantedEvent e when _workers.TryGetValue(e.WorkerId, out var w):
                var waivers = UpsertWaiver(w.Waivers, e.RuleCode, e.ExpiresAtUtc, e.Justification, e.ActorId, e.ActorDisplayName, e.OccurredAtUtc);
                _workers[e.WorkerId] = w with { Waivers = waivers, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            case WorkerPolicyAcknowledgedEvent e when _workers.TryGetValue(e.WorkerId, out var w):
                var acks = (w.PolicyAcknowledgements ?? [])
                    .Where(a => a.PolicyDocumentId != e.PolicyDocumentId)
                    .Append(new PolicyAcknowledgement(e.PolicyDocumentId, e.PolicyVersion, e.PolicyTitle, e.ActorId, e.ActorDisplayName, e.OccurredAtUtc))
                    .OrderByDescending(a => a.AcknowledgedAtUtc)
                    .ToList();
                _workers[e.WorkerId] = w with { PolicyAcknowledgements = acks, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            default:
                return false;
        }
    }

    private bool ApplyEquipmentEvent(GatePassEvent @event)
    {
        switch (@event)
        {
            case EquipmentRegisteredEvent e:
                _equipment[e.EquipmentId] = new EquipmentView(
                    e.EquipmentId, e.TenantId, e.ContractorOrgId, e.AssetCategory, e.SerialNumber, e.Label,
                    EquipmentStatus.Operational, 1, e.AssignedProfileCodes, [], e.Version, e.OccurredAtUtc);
                return true;

            case EquipmentProfilesAssignedEvent e when _equipment.TryGetValue(e.EquipmentId, out var eq):
                _equipment[e.EquipmentId] = eq with { AssignedProfileCodes = e.AssignedProfileCodes, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            case EquipmentStatusChangedEvent e when _equipment.TryGetValue(e.EquipmentId, out var eq):
                _equipment[e.EquipmentId] = eq with { Status = e.Status, BadgeVersion = e.BadgeVersion, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            case EquipmentWaiverGrantedEvent e when _equipment.TryGetValue(e.EquipmentId, out var eq):
                var eqWaivers = UpsertWaiver(eq.Waivers, e.RuleCode, e.ExpiresAtUtc, e.Justification, e.ActorId, e.ActorDisplayName, e.OccurredAtUtc);
                _equipment[e.EquipmentId] = eq with { Waivers = eqWaivers, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc };
                return true;

            case EquipmentPreUseCheckRecordedEvent e:
                ApplyEquipmentPreUseCheck(e);
                return true;

            default:
                return false;
        }
    }

    private void ApplyEquipmentPreUseCheck(EquipmentPreUseCheckRecordedEvent e)
    {
        _equipmentChecks.RemoveAll(c => c.CheckId == e.CheckId);
        _equipmentChecks.Add(new EquipmentPreUseCheckView(
            e.CheckId, e.EquipmentId, e.TenantId, e.ContractorOrgId, e.AllPassed,
            e.CriticalFailureDetected, e.ResultingStatus, e.Items, e.ActorId, e.ActorDisplayName, e.OccurredAtUtc));
        if (_equipment.TryGetValue(e.EquipmentId, out var checkedEq))
        {
            _equipment[e.EquipmentId] = checkedEq with
            {
                Status = e.ResultingStatus,
                BadgeVersion = e.BadgeVersion,
                LastPreUseCheckUtc = e.OccurredAtUtc,
                LastPreUseCheckPassed = e.AllPassed,
                Version = e.Version,
                UpdatedAtUtc = e.OccurredAtUtc
            };
        }
    }

    private bool ApplyCredentialEvent(GatePassEvent @event)
    {
        switch (@event)
        {
            case CredentialSubmittedEvent e:
                _credentials[e.CredentialId] = new ComplianceCredentialView(
                    e.CredentialId, e.TenantId, e.ContractorOrgId, e.SubjectScope, e.SubjectId, e.RuleCode,
                    e.StorageKey, e.Sha256Hex, e.FileName, e.ContentType, e.PolicyNumber,
                    e.IssuedAtUtc, e.ExpiresAtUtc, CredentialStatus.Submitted,
                    e.ActorId, e.ActorDisplayName, null, null, e.Version, e.OccurredAtUtc, e.BillingPeriod);
                return true;

            case CredentialApprovedEvent e when _credentials.TryGetValue(e.CredentialId, out var c):
                _credentials[e.CredentialId] = c with
                {
                    Status = CredentialStatus.Approved,
                    ExpiresAtUtc = e.VerifiedExpiresAtUtc ?? c.ExpiresAtUtc,
                    ReviewedByDisplayName = e.ActorDisplayName,
                    ReviewNotes = e.Notes,
                    Version = e.Version,
                    UpdatedAtUtc = e.OccurredAtUtc
                };
                return true;

            case CredentialRejectedEvent e when _credentials.TryGetValue(e.CredentialId, out var c):
                _credentials[e.CredentialId] = c with
                {
                    Status = CredentialStatus.Rejected,
                    ReviewedByDisplayName = e.ActorDisplayName,
                    ReviewNotes = e.Reason,
                    Version = e.Version,
                    UpdatedAtUtc = e.OccurredAtUtc
                };
                return true;

            case CredentialRevokedEvent e when _credentials.TryGetValue(e.CredentialId, out var c):
                _credentials[e.CredentialId] = c with
                {
                    Status = CredentialStatus.Revoked,
                    ReviewedByDisplayName = e.ActorDisplayName,
                    ReviewNotes = e.Reason,
                    Version = e.Version,
                    UpdatedAtUtc = e.OccurredAtUtc
                };
                return true;

            default:
                return false;
        }
    }

    private static List<TemporaryWaiver> UpsertWaiver(
        IReadOnlyList<TemporaryWaiver> existing,
        string ruleCode,
        DateTimeOffset expiresAtUtc,
        string justification,
        string actorId,
        string actorDisplayName,
        DateTimeOffset occurredAtUtc) =>
        existing
            .Where(x => !string.Equals(x.RuleCode, ruleCode, StringComparison.OrdinalIgnoreCase))
            .Append(new TemporaryWaiver(ruleCode, expiresAtUtc, justification, actorId, actorDisplayName, occurredAtUtc))
            .ToList();

    private void ApplyGateAccessChecked(GateAccessCheckedEvent e)
    {
        var normTenant = SlugNormalizer.Normalize(e.TenantId);
        var normSite = SlugNormalizer.Normalize(e.SiteId);

        _gateLogs[(normTenant, e.ScanId)] = new GateLogEntryView(
            e.ScanId,
            e.GateCheckAggregateId,
            e.Version,
            normTenant,
            normSite,
            e.GateId,
            e.Direction,
            e.SubjectScope,
            e.SubjectId,
            e.SubjectLabel,
            e.ContractorOrgId,
            e.PhotoStorageKey,
            e.BadgeVersion,
            e.SignatureValid,
            e.Outcome,
            e.IsOfflineSync,
            e.OfflineOutcome,
            e.HasDiscrepancy,
            e.DiscrepancyReasons,
            e.Deficiencies,
            e.Warnings,
            e.ActorId,
            e.ActorDisplayName,
            e.OccurredAtUtc,
            e.SyncedAtUtc);

        if (e.SubjectScope is not { } scope || string.IsNullOrWhiteSpace(e.SubjectId))
        {
            return;
        }

        var shouldEnter = e.Direction == GateDirection.Entry
            && (e.IsOfflineSync
                ? e.SignatureValid && string.Equals(e.OfflineOutcome, "GRANTED", StringComparison.Ordinal)
                : string.Equals(e.Outcome, "GRANTED", StringComparison.Ordinal));

        var shouldExit = e.Direction == GateDirection.Exit
            && (e.IsOfflineSync
                ? e.SignatureValid && string.Equals(e.OfflineOutcome, "GRANTED", StringComparison.Ordinal)
                : e.SignatureValid);

        if (!shouldEnter && !shouldExit)
        {
            return;
        }

        var normSubjectId = SlugNormalizer.Normalize(e.SubjectId);
        var key = (normTenant, normSite, scope, normSubjectId);
        if (_muster.TryGetValue(key, out var existing) && e.OccurredAtUtc < existing.LastEventAtUtc)
        {
            return;
        }

        if (shouldEnter)
        {
            var entry = new MusterEntryView(
                normTenant,
                normSite,
                scope,
                e.SubjectId.Trim(),
                e.SubjectLabel,
                e.ContractorOrgId,
                e.PhotoStorageKey,
                e.BadgeVersion,
                e.ScanId,
                e.GateId,
                e.OccurredAtUtc,
                e.HasDiscrepancy,
                e.DiscrepancyReasons);
            _muster[key] = new MusterState(entry, IsOnSite: true, e.OccurredAtUtc);
        }
        else
        {
            var entry = existing?.Entry ?? new MusterEntryView(
                normTenant,
                normSite,
                scope,
                e.SubjectId.Trim(),
                e.SubjectLabel,
                e.ContractorOrgId,
                e.PhotoStorageKey,
                e.BadgeVersion,
                e.ScanId,
                e.GateId,
                e.OccurredAtUtc,
                e.HasDiscrepancy,
                e.DiscrepancyReasons);
            _muster[key] = new MusterState(entry, IsOnSite: false, e.OccurredAtUtc);
        }
    }

}
