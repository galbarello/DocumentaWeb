using Documenta.Infrastructure.Normalization;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed partial class MongoGatePassReadStore
{
    public async Task ApplyEventAsync(GatePassEvent @event, CancellationToken cancellationToken = default)
    {
        var upsert = new ReplaceOptions { IsUpsert = true };

        if (!await ApplyProfileOrOrgEventAsync(@event, upsert, cancellationToken).ConfigureAwait(false)
            && !await ApplyWorkerEventAsync(@event, upsert, cancellationToken).ConfigureAwait(false)
            && !await ApplyEquipmentEventAsync(@event, upsert, cancellationToken).ConfigureAwait(false)
            && !await ApplyCredentialEventAsync(@event, upsert, cancellationToken).ConfigureAwait(false)
            && @event is GateAccessCheckedEvent gateEvent)
        {
            await ApplyGateAccessCheckedAsync(gateEvent, upsert, cancellationToken).ConfigureAwait(false);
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
                        RequiresExpiryDate = e.RequiresExpiryDate, WarningDaysBeforeExpiry = e.WarningDaysBeforeExpiry, Mandatory = e.Mandatory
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

    private async Task ApplyGateAccessCheckedAsync(GateAccessCheckedEvent e, ReplaceOptions upsert, CancellationToken cancellationToken)
    {
        var normTenant = SlugNormalizer.Normalize(e.TenantId);
        var normSite = SlugNormalizer.Normalize(e.SiteId);
        var normSubjectId = SlugNormalizer.Normalize(e.SubjectId);

        var existingLog = await _gateLogs
            .Find(x => x.TenantId == normTenant && x.ScanId == e.ScanId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var logDoc = new GateLogDoc
        {
            Id = existingLog?.Id ?? ObjectId.GenerateNewId(),
            ScanId = e.ScanId,
            GateAggregateId = e.GateCheckAggregateId,
            ChainVersion = e.Version,
            TenantId = normTenant,
            SiteId = normSite,
            GateId = e.GateId,
            Direction = e.Direction,
            SubjectScope = e.SubjectScope,
            SubjectId = normSubjectId,
            SubjectLabel = e.SubjectLabel,
            ContractorOrgId = e.ContractorOrgId,
            PhotoStorageKey = e.PhotoStorageKey,
            BadgeVersion = e.BadgeVersion,
            SignatureValid = e.SignatureValid,
            Outcome = e.Outcome,
            IsOfflineSync = e.IsOfflineSync,
            OfflineOutcome = e.OfflineOutcome,
            HasDiscrepancy = e.HasDiscrepancy,
            DiscrepancyReasons = [.. e.DiscrepancyReasons],
            Deficiencies = e.Deficiencies.Select(DeficiencySubDoc.FromModel).ToList(),
            Warnings = e.Warnings.Select(WarningSubDoc.FromModel).ToList(),
            CheckedByActorId = e.ActorId,
            CheckedByDisplayName = e.ActorDisplayName,
            CheckedAtUtc = e.OccurredAtUtc,
            SyncedAtUtc = e.SyncedAtUtc
        };

        await _gateLogs.ReplaceOneAsync(
            x => x.TenantId == normTenant && x.ScanId == e.ScanId,
            logDoc,
            upsert,
            cancellationToken).ConfigureAwait(false);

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

        var existingMuster = await _muster
            .Find(x => x.TenantId == normTenant
                && x.SiteId == normSite
                && x.SubjectScope == scope
                && x.SubjectId == normSubjectId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (existingMuster is not null && e.OccurredAtUtc < existingMuster.LastEventAtUtc)
        {
            return;
        }

        var musterDoc = shouldEnter
            ? new MusterDoc
            {
                Id = existingMuster?.Id ?? ObjectId.GenerateNewId(),
                TenantId = normTenant,
                SiteId = normSite,
                SubjectScope = scope,
                SubjectId = normSubjectId,
                SubjectLabel = e.SubjectLabel,
                ContractorOrgId = e.ContractorOrgId,
                PhotoStorageKey = e.PhotoStorageKey,
                BadgeVersion = e.BadgeVersion,
                EntryScanId = e.ScanId,
                EntryGateId = e.GateId,
                CheckedInAtUtc = e.OccurredAtUtc,
                HasDiscrepancy = e.HasDiscrepancy,
                DiscrepancyReasons = [.. e.DiscrepancyReasons],
                IsOnSite = true,
                LastEventAtUtc = e.OccurredAtUtc
            }
            : new MusterDoc
            {
                Id = existingMuster?.Id ?? ObjectId.GenerateNewId(),
                TenantId = normTenant,
                SiteId = normSite,
                SubjectScope = scope,
                SubjectId = normSubjectId,
                SubjectLabel = existingMuster?.SubjectLabel ?? e.SubjectLabel,
                ContractorOrgId = existingMuster?.ContractorOrgId ?? e.ContractorOrgId,
                PhotoStorageKey = existingMuster?.PhotoStorageKey ?? e.PhotoStorageKey,
                BadgeVersion = existingMuster?.BadgeVersion ?? e.BadgeVersion,
                EntryScanId = existingMuster?.EntryScanId ?? e.ScanId,
                EntryGateId = existingMuster?.EntryGateId ?? e.GateId,
                CheckedInAtUtc = existingMuster?.CheckedInAtUtc ?? e.OccurredAtUtc,
                HasDiscrepancy = existingMuster?.HasDiscrepancy ?? e.HasDiscrepancy,
                DiscrepancyReasons = existingMuster?.DiscrepancyReasons ?? [.. e.DiscrepancyReasons],
                IsOnSite = false,
                LastEventAtUtc = e.OccurredAtUtc
            };

        await _muster.ReplaceOneAsync(
            x => x.TenantId == normTenant
                && x.SiteId == normSite
                && x.SubjectScope == scope
                && x.SubjectId == normSubjectId,
            musterDoc,
            upsert,
            cancellationToken).ConfigureAwait(false);
    }

}
