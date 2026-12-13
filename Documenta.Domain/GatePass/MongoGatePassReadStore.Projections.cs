using Documenta.Infrastructure.Normalization;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed partial class MongoGatePassReadStore
{
    public async Task ApplyEventAsync(GatePassEvent @event, CancellationToken cancellationToken = default)
    {
        var upsert = new ReplaceOptions { IsUpsert = true };

        if (await ApplyProfileOrOrgEventAsync(@event, upsert, cancellationToken).ConfigureAwait(false))
        {
            InvalidateTenantCaches(@event.TenantId, profiles: true, orgs: true, summary: true);
        }
        else if (await ApplyWorkerEventAsync(@event, upsert, cancellationToken).ConfigureAwait(false)
            || await ApplyEquipmentEventAsync(@event, upsert, cancellationToken).ConfigureAwait(false)
            || await ApplyCredentialEventAsync(@event, upsert, cancellationToken).ConfigureAwait(false))
        {
            InvalidateTenantCaches(@event.TenantId, summary: true);
        }
        else if (@event is GateAccessCheckedEvent gateEvent)
        {
            await ApplyGateAccessCheckedAsync(gateEvent, cancellationToken).ConfigureAwait(false);
        }

        Changed?.Invoke();
    }

    private async Task<bool> ApplyProfileOrOrgEventAsync(GatePassEvent @event, ReplaceOptions upsert, CancellationToken cancellationToken)
    {
        switch (@event)
        {
            case ComplianceProfileCreatedEvent e:
                await _profiles.ReplaceOneAsync(
                    x => x.Id == e.ProfileId,
                    new ProfileDoc
                    {
                        Id = e.ProfileId, TenantId = e.TenantId, Code = e.Code, Name = e.Name,
                        Description = e.Description, Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, cancellationToken).ConfigureAwait(false);
                return true;

            case ComplianceRuleAddedEvent e:
                var profile = await _profiles.Find(x => x.Id == e.ProfileId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (profile is not null)
                {
                    profile.Rules.RemoveAll(r => string.Equals(r.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase));
                    profile.Rules.Add(new RuleSubDoc
                    {
                        RuleCode = e.RuleCode, DisplayName = e.DisplayName, AppliesTo = e.AppliesTo,
                        RequiresExpiryDate = e.RequiresExpiryDate, WarningDaysBeforeExpiry = e.WarningDaysBeforeExpiry, Mandatory = e.Mandatory,
                        Periodicity = e.Periodicity, DueDayOfMonth = e.DueDayOfMonth, GraceDays = e.GraceDays
                    });
                    profile.Version = e.Version;
                    profile.UpdatedAtUtc = e.OccurredAtUtc;
                    await _profiles.ReplaceOneAsync(x => x.Id == e.ProfileId, profile, upsert, cancellationToken).ConfigureAwait(false);
                }
                return true;

            case ComplianceRuleRemovedEvent e:
                var profToRemove = await _profiles.Find(x => x.Id == e.ProfileId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (profToRemove is not null)
                {
                    profToRemove.Rules.RemoveAll(r => string.Equals(r.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase));
                    profToRemove.Version = e.Version;
                    profToRemove.UpdatedAtUtc = e.OccurredAtUtc;
                    await _profiles.ReplaceOneAsync(x => x.Id == e.ProfileId, profToRemove, upsert, cancellationToken).ConfigureAwait(false);
                }
                return true;

            case ContractorOrgRegisteredEvent e:
                await _orgs.ReplaceOneAsync(
                    x => x.Id == e.ContractorOrgAggregateId,
                    new ContractorOrgDoc
                    {
                        Id = e.ContractorOrgAggregateId, TenantId = e.TenantId, ContractorOrgId = e.ContractorOrgId,
                        Name = e.Name, TaxId = e.TaxId, IsIndependent = e.IsIndependent, Status = SubjectStatus.Active,
                        AllowedSiteIds = [.. e.AllowedSiteIds], ContractStartUtc = e.ContractStartUtc, ContractEndUtc = e.ContractEndUtc,
                        Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, cancellationToken).ConfigureAwait(false);
                return true;

            case ContractorOrgStatusChangedEvent e:
                await _orgs.UpdateOneAsync(
                    x => x.Id == e.ContractorOrgAggregateId,
                    Builders<ContractorOrgDoc>.Update
                        .Set(x => x.Status, e.Status).Set(x => x.Version, e.Version).Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return true;

            default:
                return false;
        }
    }

    private async Task<bool> ApplyWorkerEventAsync(GatePassEvent @event, ReplaceOptions upsert, CancellationToken cancellationToken)
    {
        switch (@event)
        {
            case WorkerRegisteredEvent e:
                await _workers.ReplaceOneAsync(
                    x => x.Id == e.WorkerId,
                    new WorkerDoc
                    {
                        Id = e.WorkerId, TenantId = e.TenantId, ContractorOrgId = e.ContractorOrgId,
                        FullName = e.FullName, DocumentNumber = e.DocumentNumber, PhotoStorageKey = e.PhotoStorageKey,
                        Status = SubjectStatus.Active, BadgeVersion = 1, AssignedProfileCodes = [.. e.AssignedProfileCodes],
                        Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, cancellationToken).ConfigureAwait(false);
                return true;

            case WorkerProfilesAssignedEvent e:
                await _workers.UpdateOneAsync(
                    x => x.Id == e.WorkerId,
                    Builders<WorkerDoc>.Update
                        .Set(x => x.AssignedProfileCodes, [.. e.AssignedProfileCodes]).Set(x => x.Version, e.Version).Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return true;

            case WorkerStatusChangedEvent e:
                await _workers.UpdateOneAsync(
                    x => x.Id == e.WorkerId,
                    Builders<WorkerDoc>.Update
                        .Set(x => x.Status, e.Status).Set(x => x.BadgeVersion, e.BadgeVersion).Set(x => x.Version, e.Version).Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return true;

            case WorkerWaiverGrantedEvent e:
                var worker = await _workers.Find(x => x.Id == e.WorkerId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (worker is not null)
                {
                    worker.Waivers.RemoveAll(w => string.Equals(w.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase));
                    worker.Waivers.Add(new WaiverSubDoc
                    {
                        RuleCode = e.RuleCode, ExpiresAtUtc = e.ExpiresAtUtc, Justification = e.Justification,
                        GrantedByActorId = e.ActorId, GrantedByDisplayName = e.ActorDisplayName, GrantedAtUtc = e.OccurredAtUtc
                    });
                    worker.Version = e.Version;
                    worker.UpdatedAtUtc = e.OccurredAtUtc;
                    await _workers.ReplaceOneAsync(x => x.Id == e.WorkerId, worker, upsert, cancellationToken).ConfigureAwait(false);
                }
                return true;

            case WorkerPolicyAcknowledgedEvent e:
                var workerAck = await _workers.Find(x => x.Id == e.WorkerId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (workerAck is not null)
                {
                    workerAck.PolicyAcknowledgements.RemoveAll(a => a.PolicyDocumentId == e.PolicyDocumentId);
                    workerAck.PolicyAcknowledgements.Add(new PolicyAckSubDoc
                    {
                        PolicyDocumentId = e.PolicyDocumentId, PolicyVersion = e.PolicyVersion, PolicyTitle = e.PolicyTitle,
                        AcknowledgedByActorId = e.ActorId, AcknowledgedByDisplayName = e.ActorDisplayName, AcknowledgedAtUtc = e.OccurredAtUtc
                    });
                    workerAck.Version = e.Version;
                    workerAck.UpdatedAtUtc = e.OccurredAtUtc;
                    await _workers.ReplaceOneAsync(x => x.Id == e.WorkerId, workerAck, upsert, cancellationToken).ConfigureAwait(false);
                }
                return true;

            default:
                return false;
        }
    }

    private async Task<bool> ApplyEquipmentEventAsync(GatePassEvent @event, ReplaceOptions upsert, CancellationToken cancellationToken)
    {
        switch (@event)
        {
            case EquipmentRegisteredEvent e:
                await _equipment.ReplaceOneAsync(
                    x => x.Id == e.EquipmentId,
                    new EquipmentDoc
                    {
                        Id = e.EquipmentId, TenantId = e.TenantId, ContractorOrgId = e.ContractorOrgId,
                        AssetCategory = e.AssetCategory, SerialNumber = e.SerialNumber, Label = e.Label,
                        Status = EquipmentStatus.Operational, BadgeVersion = 1, AssignedProfileCodes = [.. e.AssignedProfileCodes],
                        Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, cancellationToken).ConfigureAwait(false);
                return true;

            case EquipmentProfilesAssignedEvent e:
                await _equipment.UpdateOneAsync(
                    x => x.Id == e.EquipmentId,
                    Builders<EquipmentDoc>.Update
                        .Set(x => x.AssignedProfileCodes, [.. e.AssignedProfileCodes]).Set(x => x.Version, e.Version).Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return true;

            case EquipmentStatusChangedEvent e:
                await _equipment.UpdateOneAsync(
                    x => x.Id == e.EquipmentId,
                    Builders<EquipmentDoc>.Update
                        .Set(x => x.Status, e.Status).Set(x => x.BadgeVersion, e.BadgeVersion).Set(x => x.Version, e.Version).Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return true;

            case EquipmentWaiverGrantedEvent e:
                var eq = await _equipment.Find(x => x.Id == e.EquipmentId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (eq is not null)
                {
                    eq.Waivers.RemoveAll(w => string.Equals(w.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase));
                    eq.Waivers.Add(new WaiverSubDoc
                    {
                        RuleCode = e.RuleCode, ExpiresAtUtc = e.ExpiresAtUtc, Justification = e.Justification,
                        GrantedByActorId = e.ActorId, GrantedByDisplayName = e.ActorDisplayName, GrantedAtUtc = e.OccurredAtUtc
                    });
                    eq.Version = e.Version;
                    eq.UpdatedAtUtc = e.OccurredAtUtc;
                    await _equipment.ReplaceOneAsync(x => x.Id == e.EquipmentId, eq, upsert, cancellationToken).ConfigureAwait(false);
                }
                return true;

            case EquipmentPreUseCheckRecordedEvent e:
                await ApplyEquipmentPreUseCheckAsync(e, upsert, cancellationToken).ConfigureAwait(false);
                return true;

            default:
                return false;
        }
    }

    private async Task ApplyEquipmentPreUseCheckAsync(EquipmentPreUseCheckRecordedEvent e, ReplaceOptions upsert, CancellationToken cancellationToken)
    {
        await _equipmentChecks.ReplaceOneAsync(
            x => x.CheckId == e.CheckId,
            new EquipmentCheckDoc
            {
                CheckId = e.CheckId, EquipmentId = e.EquipmentId,
                TenantId = SlugNormalizer.Normalize(e.TenantId), ContractorOrgId = SlugNormalizer.Normalize(e.ContractorOrgId),
                AllPassed = e.AllPassed, CriticalFailureDetected = e.CriticalFailureDetected, ResultingStatus = e.ResultingStatus,
                Items = e.Items.Select(i => new ChecklistItemSubDoc
                {
                    Code = i.Code, Label = i.Label, Passed = i.Passed, IsCritical = i.IsCritical, Notes = i.Notes
                }).ToList(),
                InspectedByActorId = e.ActorId, InspectedByDisplayName = e.ActorDisplayName, InspectedAtUtc = e.OccurredAtUtc
            }, upsert, cancellationToken).ConfigureAwait(false);

        await _equipment.UpdateOneAsync(
            x => x.Id == e.EquipmentId,
            Builders<EquipmentDoc>.Update
                .Set(x => x.Status, e.ResultingStatus).Set(x => x.BadgeVersion, e.BadgeVersion)
                .Set(x => x.LastPreUseCheckUtc, e.OccurredAtUtc).Set(x => x.LastPreUseCheckPassed, e.AllPassed)
                .Set(x => x.Version, e.Version).Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ApplyCredentialEventAsync(GatePassEvent @event, ReplaceOptions upsert, CancellationToken cancellationToken)
    {
        switch (@event)
        {
            case CredentialSubmittedEvent e:
                await _credentials.ReplaceOneAsync(
                    x => x.Id == e.CredentialId,
                    new CredentialDoc
                    {
                        Id = e.CredentialId, TenantId = e.TenantId, ContractorOrgId = e.ContractorOrgId,
                        SubjectScope = e.SubjectScope, SubjectId = e.SubjectId, RuleCode = e.RuleCode,
                        StorageKey = e.StorageKey, Sha256Hex = e.Sha256Hex, FileName = e.FileName, ContentType = e.ContentType,
                        PolicyNumber = e.PolicyNumber, IssuedAtUtc = e.IssuedAtUtc, ExpiresAtUtc = e.ExpiresAtUtc,
                        BillingPeriod = e.BillingPeriod,
                        Status = CredentialStatus.Submitted, SubmittedByActorId = e.ActorId, SubmittedByDisplayName = e.ActorDisplayName,
                        Version = e.Version, UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, cancellationToken).ConfigureAwait(false);
                return true;

            case CredentialApprovedEvent e:
                var approveUpdate = Builders<CredentialDoc>.Update
                    .Set(x => x.Status, CredentialStatus.Approved).Set(x => x.ReviewedByDisplayName, e.ActorDisplayName)
                    .Set(x => x.ReviewNotes, e.Notes).Set(x => x.Version, e.Version).Set(x => x.UpdatedAtUtc, e.OccurredAtUtc);
                if (e.VerifiedExpiresAtUtc is not null)
                {
                    approveUpdate = approveUpdate.Set(x => x.ExpiresAtUtc, e.VerifiedExpiresAtUtc);
                }
                await _credentials.UpdateOneAsync(x => x.Id == e.CredentialId, approveUpdate, cancellationToken: cancellationToken).ConfigureAwait(false);
                return true;

            case CredentialRejectedEvent e:
                await UpdateCredentialStatusAsync(e.CredentialId, CredentialStatus.Rejected, e.ActorDisplayName, e.Reason, e.Version, e.OccurredAtUtc, cancellationToken).ConfigureAwait(false);
                return true;

            case CredentialRevokedEvent e:
                await UpdateCredentialStatusAsync(e.CredentialId, CredentialStatus.Revoked, e.ActorDisplayName, e.Reason, e.Version, e.OccurredAtUtc, cancellationToken).ConfigureAwait(false);
                return true;

            default:
                return false;
        }
    }

    private Task UpdateCredentialStatusAsync(
        Guid credentialId,
        CredentialStatus status,
        string reviewerName,
        string notes,
        int version,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken) =>
        _credentials.UpdateOneAsync(
            x => x.Id == credentialId,
            Builders<CredentialDoc>.Update
                .Set(x => x.Status, status).Set(x => x.ReviewedByDisplayName, reviewerName)
                .Set(x => x.ReviewNotes, notes).Set(x => x.Version, version).Set(x => x.UpdatedAtUtc, occurredAtUtc),
            cancellationToken: cancellationToken);

    private async Task ApplyGateAccessCheckedAsync(GateAccessCheckedEvent e, CancellationToken cancellationToken)
    {
        var normTenant = SlugNormalizer.Normalize(e.TenantId);
        var normSite = SlugNormalizer.Normalize(e.SiteId);
        var normSubjectId = SlugNormalizer.Normalize(e.SubjectId);

        var logUpdate = Builders<GateLogDoc>.Update
            .SetOnInsert(x => x.Id, ObjectId.GenerateNewId())
            .Set(x => x.ScanId, e.ScanId)
            .Set(x => x.GateAggregateId, e.GateCheckAggregateId)
            .Set(x => x.ChainVersion, e.Version)
            .Set(x => x.TenantId, normTenant)
            .Set(x => x.SiteId, normSite)
            .Set(x => x.GateId, e.GateId)
            .Set(x => x.Direction, e.Direction)
            .Set(x => x.SubjectScope, e.SubjectScope)
            .Set(x => x.SubjectId, normSubjectId)
            .Set(x => x.SubjectLabel, e.SubjectLabel)
            .Set(x => x.ContractorOrgId, e.ContractorOrgId)
            .Set(x => x.PhotoStorageKey, e.PhotoStorageKey)
            .Set(x => x.BadgeVersion, e.BadgeVersion)
            .Set(x => x.SignatureValid, e.SignatureValid)
            .Set(x => x.Outcome, e.Outcome)
            .Set(x => x.IsOfflineSync, e.IsOfflineSync)
            .Set(x => x.OfflineOutcome, e.OfflineOutcome)
            .Set(x => x.HasDiscrepancy, e.HasDiscrepancy)
            .Set(x => x.DiscrepancyReasons, [.. e.DiscrepancyReasons])
            .Set(x => x.Deficiencies, e.Deficiencies.Select(DeficiencySubDoc.FromModel).ToList())
            .Set(x => x.Warnings, e.Warnings.Select(WarningSubDoc.FromModel).ToList())
            .Set(x => x.CheckedByActorId, e.ActorId)
            .Set(x => x.CheckedByDisplayName, e.ActorDisplayName)
            .Set(x => x.CheckedAtUtc, e.OccurredAtUtc)
            .Set(x => x.SyncedAtUtc, e.SyncedAtUtc);

        var logTask = _gateLogs.UpdateOneAsync(
            x => x.TenantId == normTenant && x.ScanId == e.ScanId,
            logUpdate,
            new UpdateOptions { IsUpsert = true },
            cancellationToken);

        var musterTask = TryUpdateMusterAsync(e, normTenant, normSite, normSubjectId, cancellationToken);
        await Task.WhenAll(logTask, musterTask).ConfigureAwait(false);
    }

    private async Task TryUpdateMusterAsync(
        GateAccessCheckedEvent e,
        string normTenant,
        string normSite,
        string normSubjectId,
        CancellationToken cancellationToken)
    {
        if (e.SubjectScope is not { } scope || string.IsNullOrWhiteSpace(normSubjectId))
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

        var filter = Builders<MusterDoc>.Filter.Eq(x => x.TenantId, normTenant)
            & Builders<MusterDoc>.Filter.Eq(x => x.SiteId, normSite)
            & Builders<MusterDoc>.Filter.Eq(x => x.SubjectScope, scope)
            & Builders<MusterDoc>.Filter.Eq(x => x.SubjectId, normSubjectId);

        if (shouldEnter)
        {
            var enterUpdate = Builders<MusterDoc>.Update
                .SetOnInsert(x => x.Id, ObjectId.GenerateNewId())
                .Set(x => x.TenantId, normTenant)
                .Set(x => x.SiteId, normSite)
                .Set(x => x.SubjectScope, scope)
                .Set(x => x.SubjectId, normSubjectId)
                .Set(x => x.SubjectLabel, e.SubjectLabel)
                .Set(x => x.ContractorOrgId, e.ContractorOrgId)
                .Set(x => x.PhotoStorageKey, e.PhotoStorageKey)
                .Set(x => x.BadgeVersion, e.BadgeVersion)
                .Set(x => x.EntryScanId, e.ScanId)
                .Set(x => x.EntryGateId, e.GateId)
                .Set(x => x.CheckedInAtUtc, e.OccurredAtUtc)
                .Set(x => x.HasDiscrepancy, e.HasDiscrepancy)
                .Set(x => x.DiscrepancyReasons, [.. e.DiscrepancyReasons])
                .Set(x => x.IsOnSite, true)
                .Set(x => x.LastEventAtUtc, e.OccurredAtUtc);

            // Only overwrite if no newer event already projected
            var conditionalFilter = filter & Builders<MusterDoc>.Filter.Lte(x => x.LastEventAtUtc, e.OccurredAtUtc);
            try
            {
                await _muster.UpdateOneAsync(conditionalFilter, enterUpdate, new UpdateOptions { IsUpsert = true }, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                // Existing doc has a newer LastEventAtUtc; ignore out-of-order older event.
            }

            return;
        }

        var exitUpdate = Builders<MusterDoc>.Update
            .SetOnInsert(x => x.Id, ObjectId.GenerateNewId())
            .SetOnInsert(x => x.TenantId, normTenant)
            .SetOnInsert(x => x.SiteId, normSite)
            .SetOnInsert(x => x.SubjectScope, scope)
            .SetOnInsert(x => x.SubjectId, normSubjectId)
            .SetOnInsert(x => x.SubjectLabel, e.SubjectLabel)
            .SetOnInsert(x => x.ContractorOrgId, e.ContractorOrgId)
            .SetOnInsert(x => x.PhotoStorageKey, e.PhotoStorageKey)
            .SetOnInsert(x => x.BadgeVersion, e.BadgeVersion)
            .SetOnInsert(x => x.EntryScanId, e.ScanId)
            .SetOnInsert(x => x.EntryGateId, e.GateId)
            .SetOnInsert(x => x.CheckedInAtUtc, e.OccurredAtUtc)
            .SetOnInsert(x => x.HasDiscrepancy, e.HasDiscrepancy)
            .SetOnInsert(x => x.DiscrepancyReasons, [.. e.DiscrepancyReasons])
            .Set(x => x.IsOnSite, false)
            .Set(x => x.LastEventAtUtc, e.OccurredAtUtc);

        var exitFilter = filter & Builders<MusterDoc>.Filter.Lte(x => x.LastEventAtUtc, e.OccurredAtUtc);
        try
        {
            await _muster.UpdateOneAsync(exitFilter, exitUpdate, new UpdateOptions { IsUpsert = true }, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // Existing doc has a newer LastEventAtUtc; ignore out-of-order older event.
        }
    }

}
