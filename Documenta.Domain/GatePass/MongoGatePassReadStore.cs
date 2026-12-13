using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed class MongoGatePassReadStore(IMongoDatabase database) : IGatePassReadStore
{
    private readonly IMongoCollection<ProfileDoc> _profiles = database.GetCollection<ProfileDoc>("gp_profiles");
    private readonly IMongoCollection<ContractorOrgDoc> _orgs = database.GetCollection<ContractorOrgDoc>("gp_contractors");
    private readonly IMongoCollection<WorkerDoc> _workers = database.GetCollection<WorkerDoc>("gp_workers");
    private readonly IMongoCollection<EquipmentDoc> _equipment = database.GetCollection<EquipmentDoc>("gp_equipment");
    private readonly IMongoCollection<CredentialDoc> _credentials = database.GetCollection<CredentialDoc>("gp_credentials");
    private readonly IMongoCollection<GateLogDoc> _gateLogs = database.GetCollection<GateLogDoc>("gp_gate_logs");
    private readonly IMongoCollection<MusterDoc> _muster = database.GetCollection<MusterDoc>("gp_muster");
    private readonly IMongoCollection<EquipmentCheckDoc> _equipmentChecks = database.GetCollection<EquipmentCheckDoc>("gp_equipment_checks");

    public event Action? Changed;

    private sealed class ProfileDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public List<RuleSubDoc> Rules { get; set; } = [];
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public ComplianceProfileView ToView() =>
            new(Id, TenantId, Code, Name, Description,
                Rules.Select(r => new ComplianceRuleDefinition(r.RuleCode, r.DisplayName, r.AppliesTo, r.RequiresExpiryDate, r.WarningDaysBeforeExpiry, r.Mandatory)).ToList(),
                Version, UpdatedAtUtc);
    }

    private sealed class RuleSubDoc
    {
        public string RuleCode { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public RuleSubjectScope AppliesTo { get; set; }
        public bool RequiresExpiryDate { get; set; }
        public int WarningDaysBeforeExpiry { get; set; }
        public bool Mandatory { get; set; }
    }

    private sealed class WaiverSubDoc
    {
        public string RuleCode { get; set; } = string.Empty;
        public DateTimeOffset ExpiresAtUtc { get; set; }
        public string Justification { get; set; } = string.Empty;
        public string GrantedByActorId { get; set; } = string.Empty;
        public string GrantedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset GrantedAtUtc { get; set; }

        public TemporaryWaiver ToModel() =>
            new(RuleCode, ExpiresAtUtc, Justification, GrantedByActorId, GrantedByDisplayName, GrantedAtUtc);
    }

    private sealed class ContractorOrgDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string TaxId { get; set; } = string.Empty;
        public bool IsIndependent { get; set; }
        public SubjectStatus Status { get; set; }
        public List<string> AllowedSiteIds { get; set; } = [];
        public DateTimeOffset? ContractStartUtc { get; set; }
        public DateTimeOffset? ContractEndUtc { get; set; }
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public ContractorOrgView ToView() =>
            new(Id, TenantId, ContractorOrgId, Name, TaxId, IsIndependent, Status,
                AllowedSiteIds, ContractStartUtc, ContractEndUtc, Version, UpdatedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class PolicyAckSubDoc
    {
        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid PolicyDocumentId { get; set; }
        public int PolicyVersion { get; set; }
        public string PolicyTitle { get; set; } = string.Empty;
        public string AcknowledgedByActorId { get; set; } = string.Empty;
        public string AcknowledgedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset AcknowledgedAtUtc { get; set; }

        public PolicyAcknowledgement ToModel() =>
            new(PolicyDocumentId, PolicyVersion, PolicyTitle, AcknowledgedByActorId, AcknowledgedByDisplayName, AcknowledgedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class WorkerDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string DocumentNumber { get; set; } = string.Empty;
        public string? PhotoStorageKey { get; set; }
        public SubjectStatus Status { get; set; }
        public int BadgeVersion { get; set; }
        public List<string> AssignedProfileCodes { get; set; } = [];
        public List<WaiverSubDoc> Waivers { get; set; } = [];
        public List<PolicyAckSubDoc> PolicyAcknowledgements { get; set; } = [];
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public WorkerView ToView() =>
            new(Id, TenantId, ContractorOrgId, FullName, DocumentNumber, PhotoStorageKey,
                Status, BadgeVersion, AssignedProfileCodes, Waivers.Select(w => w.ToModel()).ToList(),
                Version, UpdatedAtUtc, PolicyAcknowledgements.Select(a => a.ToModel()).ToList());
    }

    [BsonIgnoreExtraElements]
    private sealed class EquipmentDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string AssetCategory { get; set; } = string.Empty;
        public string SerialNumber { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public EquipmentStatus Status { get; set; }
        public int BadgeVersion { get; set; }
        public List<string> AssignedProfileCodes { get; set; } = [];
        public List<WaiverSubDoc> Waivers { get; set; } = [];
        public DateTimeOffset? LastPreUseCheckUtc { get; set; }
        public bool? LastPreUseCheckPassed { get; set; }
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public EquipmentView ToView() =>
            new(Id, TenantId, ContractorOrgId, AssetCategory, SerialNumber, Label,
                Status, BadgeVersion, AssignedProfileCodes, Waivers.Select(w => w.ToModel()).ToList(),
                Version, UpdatedAtUtc, LastPreUseCheckUtc, LastPreUseCheckPassed);
    }

    [BsonIgnoreExtraElements]
    private sealed class ChecklistItemSubDoc
    {
        public string Code { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public bool Passed { get; set; }
        public bool IsCritical { get; set; }
        public string? Notes { get; set; }

        public ChecklistItemAnswer ToModel() => new(Code, Label, Passed, IsCritical, Notes);
    }

    [BsonIgnoreExtraElements]
    private sealed class EquipmentCheckDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid CheckId { get; set; }
        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid EquipmentId { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public bool AllPassed { get; set; }
        public bool CriticalFailureDetected { get; set; }
        public EquipmentStatus ResultingStatus { get; set; }
        public List<ChecklistItemSubDoc> Items { get; set; } = [];
        public string InspectedByActorId { get; set; } = string.Empty;
        public string InspectedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset InspectedAtUtc { get; set; }

        public EquipmentPreUseCheckView ToView() =>
            new(CheckId, EquipmentId, TenantId, ContractorOrgId, AllPassed, CriticalFailureDetected, ResultingStatus,
                Items.Select(i => i.ToModel()).ToList(), InspectedByActorId, InspectedByDisplayName, InspectedAtUtc);
    }

    private sealed class CredentialDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public RuleSubjectScope SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string RuleCode { get; set; } = string.Empty;
        public string StorageKey { get; set; } = string.Empty;
        public string Sha256Hex { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = string.Empty;
        public string? PolicyNumber { get; set; }
        public DateTimeOffset IssuedAtUtc { get; set; }
        public DateTimeOffset? ExpiresAtUtc { get; set; }
        public CredentialStatus Status { get; set; }
        public string SubmittedByActorId { get; set; } = string.Empty;
        public string SubmittedByDisplayName { get; set; } = string.Empty;
        public string? ReviewedByDisplayName { get; set; }
        public string? ReviewNotes { get; set; }
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public ComplianceCredentialView ToView() =>
            new(Id, TenantId, ContractorOrgId, SubjectScope, SubjectId, RuleCode,
                StorageKey, Sha256Hex, FileName, ContentType, PolicyNumber,
                IssuedAtUtc, ExpiresAtUtc, Status, SubmittedByActorId, SubmittedByDisplayName,
                ReviewedByDisplayName, ReviewNotes, Version, UpdatedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class DeficiencySubDoc
    {
        public string RuleCode { get; set; } = string.Empty;
        public string RuleName { get; set; } = string.Empty;
        public RuleSubjectScope Scope { get; set; }
        public string Reason { get; set; } = string.Empty;

        public ClearanceDeficiency ToModel() => new(RuleCode, RuleName, Scope, Reason);

        public static DeficiencySubDoc FromModel(ClearanceDeficiency d) =>
            new() { RuleCode = d.RuleCode, RuleName = d.RuleName, Scope = d.Scope, Reason = d.Reason };
    }

    [BsonIgnoreExtraElements]
    private sealed class WarningSubDoc
    {
        public string RuleCode { get; set; } = string.Empty;
        public string RuleName { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset? ExpiresAtUtc { get; set; }

        public ClearanceWarning ToModel() => new(RuleCode, RuleName, Message, ExpiresAtUtc);

        public static WarningSubDoc FromModel(ClearanceWarning w) =>
            new() { RuleCode = w.RuleCode, RuleName = w.RuleName, Message = w.Message, ExpiresAtUtc = w.ExpiresAtUtc };
    }

    [BsonIgnoreExtraElements]
    private sealed class GateLogDoc
    {
        [BsonId]
        public ObjectId Id { get; set; }

        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid ScanId { get; set; }

        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid GateAggregateId { get; set; }

        public int ChainVersion { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string SiteId { get; set; } = string.Empty;
        public string GateId { get; set; } = string.Empty;
        public GateDirection Direction { get; set; }
        public RuleSubjectScope? SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string SubjectLabel { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string? PhotoStorageKey { get; set; }
        public int BadgeVersion { get; set; }
        public bool SignatureValid { get; set; }
        public string Outcome { get; set; } = string.Empty;
        public bool IsOfflineSync { get; set; }
        public string? OfflineOutcome { get; set; }
        public bool HasDiscrepancy { get; set; }
        public List<string> DiscrepancyReasons { get; set; } = [];
        public List<DeficiencySubDoc> Deficiencies { get; set; } = [];
        public List<WarningSubDoc> Warnings { get; set; } = [];
        public string CheckedByActorId { get; set; } = string.Empty;
        public string CheckedByDisplayName { get; set; } = string.Empty;
        public DateTimeOffset CheckedAtUtc { get; set; }
        public DateTimeOffset? SyncedAtUtc { get; set; }

        public GateLogEntryView ToView() =>
            new(ScanId, GateAggregateId, ChainVersion, TenantId, SiteId, GateId, Direction,
                SubjectScope, SubjectId, SubjectLabel, ContractorOrgId, PhotoStorageKey,
                BadgeVersion, SignatureValid, Outcome, IsOfflineSync, OfflineOutcome,
                HasDiscrepancy, DiscrepancyReasons,
                Deficiencies.Select(d => d.ToModel()).ToList(),
                Warnings.Select(w => w.ToModel()).ToList(),
                CheckedByActorId, CheckedByDisplayName, CheckedAtUtc, SyncedAtUtc);
    }

    [BsonIgnoreExtraElements]
    private sealed class MusterDoc
    {
        [BsonId]
        public ObjectId Id { get; set; }

        public string TenantId { get; set; } = string.Empty;
        public string SiteId { get; set; } = string.Empty;
        public RuleSubjectScope SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string SubjectLabel { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string? PhotoStorageKey { get; set; }
        public int BadgeVersion { get; set; }

        [BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid EntryScanId { get; set; }

        public string EntryGateId { get; set; } = string.Empty;
        public DateTimeOffset CheckedInAtUtc { get; set; }
        public bool HasDiscrepancy { get; set; }
        public List<string> DiscrepancyReasons { get; set; } = [];
        public bool IsOnSite { get; set; }
        public DateTimeOffset LastEventAtUtc { get; set; }

        public MusterEntryView ToView() =>
            new(TenantId, SiteId, SubjectScope, SubjectId, SubjectLabel, ContractorOrgId,
                PhotoStorageKey, BadgeVersion, EntryScanId, EntryGateId, CheckedInAtUtc,
                HasDiscrepancy, DiscrepancyReasons);
    }

    public async Task EnsureIndexesAsync(CancellationToken ct = default)
    {
        await _profiles.Indexes.CreateOneAsync(
            new CreateIndexModel<ProfileDoc>(
                Builders<ProfileDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.Code),
                new CreateIndexOptions { Name = "ix_gp_profiles_tenant_code" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _orgs.Indexes.CreateOneAsync(
            new CreateIndexModel<ContractorOrgDoc>(
                Builders<ContractorOrgDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.ContractorOrgId),
                new CreateIndexOptions { Name = "ix_gp_orgs_tenant_org" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _workers.Indexes.CreateOneAsync(
            new CreateIndexModel<WorkerDoc>(
                Builders<WorkerDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.ContractorOrgId),
                new CreateIndexOptions { Name = "ix_gp_workers_tenant_org" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _equipment.Indexes.CreateOneAsync(
            new CreateIndexModel<EquipmentDoc>(
                Builders<EquipmentDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.ContractorOrgId),
                new CreateIndexOptions { Name = "ix_gp_equipment_tenant_org" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _credentials.Indexes.CreateOneAsync(
            new CreateIndexModel<CredentialDoc>(
                Builders<CredentialDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.SubjectScope)
                    .Ascending(x => x.SubjectId)
                    .Ascending(x => x.RuleCode),
                new CreateIndexOptions { Name = "ix_gp_credentials_tenant_subject_rule" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _gateLogs.Indexes.CreateOneAsync(
            new CreateIndexModel<GateLogDoc>(
                Builders<GateLogDoc>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.ScanId),
                new CreateIndexOptions { Name = "ux_gp_gate_logs_tenant_scan", Unique = true }),
            cancellationToken: ct).ConfigureAwait(false);

        await _gateLogs.Indexes.CreateOneAsync(
            new CreateIndexModel<GateLogDoc>(
                Builders<GateLogDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.SiteId)
                    .Descending(x => x.CheckedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_gate_logs_tenant_site_time" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _muster.Indexes.CreateOneAsync(
            new CreateIndexModel<MusterDoc>(
                Builders<MusterDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.SiteId)
                    .Ascending(x => x.SubjectScope)
                    .Ascending(x => x.SubjectId),
                new CreateIndexOptions { Name = "ux_gp_muster_tenant_site_subject", Unique = true }),
            cancellationToken: ct).ConfigureAwait(false);

        await _muster.Indexes.CreateOneAsync(
            new CreateIndexModel<MusterDoc>(
                Builders<MusterDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.IsOnSite)
                    .Ascending(x => x.SiteId),
                new CreateIndexOptions { Name = "ix_gp_muster_tenant_onsite" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _equipmentChecks.Indexes.CreateOneAsync(
            new CreateIndexModel<EquipmentCheckDoc>(
                Builders<EquipmentCheckDoc>.IndexKeys
                    .Ascending(x => x.TenantId)
                    .Ascending(x => x.EquipmentId)
                    .Descending(x => x.InspectedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_equipment_checks_tenant_equip_time" }),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task ResetAsync(CancellationToken ct = default)
    {
        await _profiles.DeleteManyAsync(FilterDefinition<ProfileDoc>.Empty, ct).ConfigureAwait(false);
        await _orgs.DeleteManyAsync(FilterDefinition<ContractorOrgDoc>.Empty, ct).ConfigureAwait(false);
        await _workers.DeleteManyAsync(FilterDefinition<WorkerDoc>.Empty, ct).ConfigureAwait(false);
        await _equipment.DeleteManyAsync(FilterDefinition<EquipmentDoc>.Empty, ct).ConfigureAwait(false);
        await _credentials.DeleteManyAsync(FilterDefinition<CredentialDoc>.Empty, ct).ConfigureAwait(false);
        await _gateLogs.DeleteManyAsync(FilterDefinition<GateLogDoc>.Empty, ct).ConfigureAwait(false);
        await _muster.DeleteManyAsync(FilterDefinition<MusterDoc>.Empty, ct).ConfigureAwait(false);
        await _equipmentChecks.DeleteManyAsync(FilterDefinition<EquipmentCheckDoc>.Empty, ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    public async Task ApplyEventAsync(GatePassEvent @event, CancellationToken ct = default)
    {
        var upsert = new ReplaceOptions { IsUpsert = true };

        switch (@event)
        {
            case ComplianceProfileCreatedEvent e:
                await _profiles.ReplaceOneAsync(
                    x => x.Id == e.ProfileId,
                    new ProfileDoc
                    {
                        Id = e.ProfileId,
                        TenantId = e.TenantId,
                        Code = e.Code,
                        Name = e.Name,
                        Description = e.Description,
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, ct).ConfigureAwait(false);
                break;

            case ComplianceRuleAddedEvent e:
                var profile = await _profiles.Find(x => x.Id == e.ProfileId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (profile is not null)
                {
                    profile.Rules.RemoveAll(r => string.Equals(r.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase));
                    profile.Rules.Add(new RuleSubDoc
                    {
                        RuleCode = e.RuleCode,
                        DisplayName = e.DisplayName,
                        AppliesTo = e.AppliesTo,
                        RequiresExpiryDate = e.RequiresExpiryDate,
                        WarningDaysBeforeExpiry = e.WarningDaysBeforeExpiry,
                        Mandatory = e.Mandatory
                    });
                    profile.Version = e.Version;
                    profile.UpdatedAtUtc = e.OccurredAtUtc;
                    await _profiles.ReplaceOneAsync(x => x.Id == e.ProfileId, profile, upsert, ct).ConfigureAwait(false);
                }
                break;

            case ComplianceRuleRemovedEvent e:
                var profToRemove = await _profiles.Find(x => x.Id == e.ProfileId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (profToRemove is not null)
                {
                    profToRemove.Rules.RemoveAll(r => string.Equals(r.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase));
                    profToRemove.Version = e.Version;
                    profToRemove.UpdatedAtUtc = e.OccurredAtUtc;
                    await _profiles.ReplaceOneAsync(x => x.Id == e.ProfileId, profToRemove, upsert, ct).ConfigureAwait(false);
                }
                break;

            case ContractorOrgRegisteredEvent e:
                await _orgs.ReplaceOneAsync(
                    x => x.Id == e.ContractorOrgAggregateId,
                    new ContractorOrgDoc
                    {
                        Id = e.ContractorOrgAggregateId,
                        TenantId = e.TenantId,
                        ContractorOrgId = e.ContractorOrgId,
                        Name = e.Name,
                        TaxId = e.TaxId,
                        IsIndependent = e.IsIndependent,
                        Status = SubjectStatus.Active,
                        AllowedSiteIds = [.. e.AllowedSiteIds],
                        ContractStartUtc = e.ContractStartUtc,
                        ContractEndUtc = e.ContractEndUtc,
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, ct).ConfigureAwait(false);
                break;

            case ContractorOrgStatusChangedEvent e:
                await _orgs.UpdateOneAsync(
                    x => x.Id == e.ContractorOrgAggregateId,
                    Builders<ContractorOrgDoc>.Update
                        .Set(x => x.Status, e.Status)
                        .Set(x => x.Version, e.Version)
                        .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: ct).ConfigureAwait(false);
                break;

            case WorkerRegisteredEvent e:
                await _workers.ReplaceOneAsync(
                    x => x.Id == e.WorkerId,
                    new WorkerDoc
                    {
                        Id = e.WorkerId,
                        TenantId = e.TenantId,
                        ContractorOrgId = e.ContractorOrgId,
                        FullName = e.FullName,
                        DocumentNumber = e.DocumentNumber,
                        PhotoStorageKey = e.PhotoStorageKey,
                        Status = SubjectStatus.Active,
                        BadgeVersion = 1,
                        AssignedProfileCodes = [.. e.AssignedProfileCodes],
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, ct).ConfigureAwait(false);
                break;

            case WorkerProfilesAssignedEvent e:
                await _workers.UpdateOneAsync(
                    x => x.Id == e.WorkerId,
                    Builders<WorkerDoc>.Update
                        .Set(x => x.AssignedProfileCodes, [.. e.AssignedProfileCodes])
                        .Set(x => x.Version, e.Version)
                        .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: ct).ConfigureAwait(false);
                break;

            case WorkerStatusChangedEvent e:
                await _workers.UpdateOneAsync(
                    x => x.Id == e.WorkerId,
                    Builders<WorkerDoc>.Update
                        .Set(x => x.Status, e.Status)
                        .Set(x => x.BadgeVersion, e.BadgeVersion)
                        .Set(x => x.Version, e.Version)
                        .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: ct).ConfigureAwait(false);
                break;

            case WorkerWaiverGrantedEvent e:
                var worker = await _workers.Find(x => x.Id == e.WorkerId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (worker is not null)
                {
                    worker.Waivers.RemoveAll(w => string.Equals(w.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase));
                    worker.Waivers.Add(new WaiverSubDoc
                    {
                        RuleCode = e.RuleCode,
                        ExpiresAtUtc = e.ExpiresAtUtc,
                        Justification = e.Justification,
                        GrantedByActorId = e.ActorId,
                        GrantedByDisplayName = e.ActorDisplayName,
                        GrantedAtUtc = e.OccurredAtUtc
                    });
                    worker.Version = e.Version;
                    worker.UpdatedAtUtc = e.OccurredAtUtc;
                    await _workers.ReplaceOneAsync(x => x.Id == e.WorkerId, worker, upsert, ct).ConfigureAwait(false);
                }
                break;

            case WorkerPolicyAcknowledgedEvent e:
                var workerAck = await _workers.Find(x => x.Id == e.WorkerId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (workerAck is not null)
                {
                    workerAck.PolicyAcknowledgements.RemoveAll(a => a.PolicyDocumentId == e.PolicyDocumentId);
                    workerAck.PolicyAcknowledgements.Add(new PolicyAckSubDoc
                    {
                        PolicyDocumentId = e.PolicyDocumentId,
                        PolicyVersion = e.PolicyVersion,
                        PolicyTitle = e.PolicyTitle,
                        AcknowledgedByActorId = e.ActorId,
                        AcknowledgedByDisplayName = e.ActorDisplayName,
                        AcknowledgedAtUtc = e.OccurredAtUtc
                    });
                    workerAck.Version = e.Version;
                    workerAck.UpdatedAtUtc = e.OccurredAtUtc;
                    await _workers.ReplaceOneAsync(x => x.Id == e.WorkerId, workerAck, upsert, ct).ConfigureAwait(false);
                }
                break;

            case EquipmentRegisteredEvent e:
                await _equipment.ReplaceOneAsync(
                    x => x.Id == e.EquipmentId,
                    new EquipmentDoc
                    {
                        Id = e.EquipmentId,
                        TenantId = e.TenantId,
                        ContractorOrgId = e.ContractorOrgId,
                        AssetCategory = e.AssetCategory,
                        SerialNumber = e.SerialNumber,
                        Label = e.Label,
                        Status = EquipmentStatus.Operational,
                        BadgeVersion = 1,
                        AssignedProfileCodes = [.. e.AssignedProfileCodes],
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, ct).ConfigureAwait(false);
                break;

            case EquipmentProfilesAssignedEvent e:
                await _equipment.UpdateOneAsync(
                    x => x.Id == e.EquipmentId,
                    Builders<EquipmentDoc>.Update
                        .Set(x => x.AssignedProfileCodes, [.. e.AssignedProfileCodes])
                        .Set(x => x.Version, e.Version)
                        .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: ct).ConfigureAwait(false);
                break;

            case EquipmentStatusChangedEvent e:
                await _equipment.UpdateOneAsync(
                    x => x.Id == e.EquipmentId,
                    Builders<EquipmentDoc>.Update
                        .Set(x => x.Status, e.Status)
                        .Set(x => x.BadgeVersion, e.BadgeVersion)
                        .Set(x => x.Version, e.Version)
                        .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: ct).ConfigureAwait(false);
                break;

            case EquipmentWaiverGrantedEvent e:
                var eq = await _equipment.Find(x => x.Id == e.EquipmentId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (eq is not null)
                {
                    eq.Waivers.RemoveAll(w => string.Equals(w.RuleCode, e.RuleCode, StringComparison.OrdinalIgnoreCase));
                    eq.Waivers.Add(new WaiverSubDoc
                    {
                        RuleCode = e.RuleCode,
                        ExpiresAtUtc = e.ExpiresAtUtc,
                        Justification = e.Justification,
                        GrantedByActorId = e.ActorId,
                        GrantedByDisplayName = e.ActorDisplayName,
                        GrantedAtUtc = e.OccurredAtUtc
                    });
                    eq.Version = e.Version;
                    eq.UpdatedAtUtc = e.OccurredAtUtc;
                    await _equipment.ReplaceOneAsync(x => x.Id == e.EquipmentId, eq, upsert, ct).ConfigureAwait(false);
                }
                break;

            case EquipmentPreUseCheckRecordedEvent e:
                await _equipmentChecks.ReplaceOneAsync(
                    x => x.CheckId == e.CheckId,
                    new EquipmentCheckDoc
                    {
                        CheckId = e.CheckId,
                        EquipmentId = e.EquipmentId,
                        TenantId = e.TenantId.Trim().ToLowerInvariant(),
                        ContractorOrgId = e.ContractorOrgId.Trim().ToLowerInvariant(),
                        AllPassed = e.AllPassed,
                        CriticalFailureDetected = e.CriticalFailureDetected,
                        ResultingStatus = e.ResultingStatus,
                        Items = e.Items.Select(i => new ChecklistItemSubDoc
                        {
                            Code = i.Code,
                            Label = i.Label,
                            Passed = i.Passed,
                            IsCritical = i.IsCritical,
                            Notes = i.Notes
                        }).ToList(),
                        InspectedByActorId = e.ActorId,
                        InspectedByDisplayName = e.ActorDisplayName,
                        InspectedAtUtc = e.OccurredAtUtc
                    }, upsert, ct).ConfigureAwait(false);

                await _equipment.UpdateOneAsync(
                    x => x.Id == e.EquipmentId,
                    Builders<EquipmentDoc>.Update
                        .Set(x => x.Status, e.ResultingStatus)
                        .Set(x => x.BadgeVersion, e.BadgeVersion)
                        .Set(x => x.LastPreUseCheckUtc, e.OccurredAtUtc)
                        .Set(x => x.LastPreUseCheckPassed, e.AllPassed)
                        .Set(x => x.Version, e.Version)
                        .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: ct).ConfigureAwait(false);
                break;

            case CredentialSubmittedEvent e:
                await _credentials.ReplaceOneAsync(
                    x => x.Id == e.CredentialId,
                    new CredentialDoc
                    {
                        Id = e.CredentialId,
                        TenantId = e.TenantId,
                        ContractorOrgId = e.ContractorOrgId,
                        SubjectScope = e.SubjectScope,
                        SubjectId = e.SubjectId,
                        RuleCode = e.RuleCode,
                        StorageKey = e.StorageKey,
                        Sha256Hex = e.Sha256Hex,
                        FileName = e.FileName,
                        ContentType = e.ContentType,
                        PolicyNumber = e.PolicyNumber,
                        IssuedAtUtc = e.IssuedAtUtc,
                        ExpiresAtUtc = e.ExpiresAtUtc,
                        Status = CredentialStatus.Submitted,
                        SubmittedByActorId = e.ActorId,
                        SubmittedByDisplayName = e.ActorDisplayName,
                        Version = e.Version,
                        UpdatedAtUtc = e.OccurredAtUtc
                    }, upsert, ct).ConfigureAwait(false);
                break;

            case CredentialApprovedEvent e:
                var approveUpdate = Builders<CredentialDoc>.Update
                    .Set(x => x.Status, CredentialStatus.Approved)
                    .Set(x => x.ReviewedByDisplayName, e.ActorDisplayName)
                    .Set(x => x.ReviewNotes, e.Notes)
                    .Set(x => x.Version, e.Version)
                    .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc);
                if (e.VerifiedExpiresAtUtc is not null)
                {
                    approveUpdate = approveUpdate.Set(x => x.ExpiresAtUtc, e.VerifiedExpiresAtUtc);
                }
                await _credentials.UpdateOneAsync(x => x.Id == e.CredentialId, approveUpdate, cancellationToken: ct).ConfigureAwait(false);
                break;

            case CredentialRejectedEvent e:
                await _credentials.UpdateOneAsync(
                    x => x.Id == e.CredentialId,
                    Builders<CredentialDoc>.Update
                        .Set(x => x.Status, CredentialStatus.Rejected)
                        .Set(x => x.ReviewedByDisplayName, e.ActorDisplayName)
                        .Set(x => x.ReviewNotes, e.Reason)
                        .Set(x => x.Version, e.Version)
                        .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: ct).ConfigureAwait(false);
                break;

            case CredentialRevokedEvent e:
                await _credentials.UpdateOneAsync(
                    x => x.Id == e.CredentialId,
                    Builders<CredentialDoc>.Update
                        .Set(x => x.Status, CredentialStatus.Revoked)
                        .Set(x => x.ReviewedByDisplayName, e.ActorDisplayName)
                        .Set(x => x.ReviewNotes, e.Reason)
                        .Set(x => x.Version, e.Version)
                        .Set(x => x.UpdatedAtUtc, e.OccurredAtUtc),
                    cancellationToken: ct).ConfigureAwait(false);
                break;

            case GateAccessCheckedEvent e:
                await ApplyGateAccessCheckedAsync(e, upsert, ct).ConfigureAwait(false);
                break;
        }

        Changed?.Invoke();
    }

    private async Task ApplyGateAccessCheckedAsync(GateAccessCheckedEvent e, ReplaceOptions upsert, CancellationToken ct)
    {
        var normTenant = e.TenantId.Trim().ToLowerInvariant();
        var normSite = e.SiteId.Trim().ToLowerInvariant();
        var normSubjectId = e.SubjectId.Trim().ToLowerInvariant();

        var existingLog = await _gateLogs
            .Find(x => x.TenantId == normTenant && x.ScanId == e.ScanId)
            .FirstOrDefaultAsync(ct)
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
            ct).ConfigureAwait(false);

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
            .FirstOrDefaultAsync(ct)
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
            ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ComplianceProfileView>> GetProfilesAsync(string tenantId, CancellationToken ct = default)
    {
        var normalized = tenantId.Trim().ToLowerInvariant();
        var docs = await _profiles.Find(x => x.TenantId == normalized).SortBy(x => x.Code).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<ComplianceProfileView?> GetProfileByIdAsync(string tenantId, Guid profileId, CancellationToken ct = default)
    {
        var normalized = tenantId.Trim().ToLowerInvariant();
        var doc = await _profiles.Find(x => x.Id == profileId && x.TenantId == normalized).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<ContractorOrgView>> GetContractorOrgsAsync(string tenantId, CancellationToken ct = default)
    {
        var normalized = tenantId.Trim().ToLowerInvariant();
        var docs = await _orgs.Find(x => x.TenantId == normalized).SortBy(x => x.Name).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<ContractorOrgView?> GetContractorOrgAsync(string tenantId, string contractorOrgId, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var normOrg = contractorOrgId.Trim().ToLowerInvariant();
        var doc = await _orgs.Find(x => x.TenantId == normTenant && x.ContractorOrgId == normOrg).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<WorkerView>> GetWorkersAsync(string tenantId, string? contractorOrgId = null, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var filter = Builders<WorkerDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<WorkerDoc>.Filter.Eq(x => x.ContractorOrgId, contractorOrgId.Trim().ToLowerInvariant());
        }
        var docs = await _workers.Find(filter).SortBy(x => x.FullName).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<WorkerView?> GetWorkerByIdAsync(string tenantId, Guid workerId, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var doc = await _workers.Find(x => x.Id == workerId && x.TenantId == normTenant).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<EquipmentView>> GetEquipmentAsync(string tenantId, string? contractorOrgId = null, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var filter = Builders<EquipmentDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<EquipmentDoc>.Filter.Eq(x => x.ContractorOrgId, contractorOrgId.Trim().ToLowerInvariant());
        }
        var docs = await _equipment.Find(filter).SortBy(x => x.Label).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<EquipmentView?> GetEquipmentByIdAsync(string tenantId, Guid equipmentId, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var doc = await _equipment.Find(x => x.Id == equipmentId && x.TenantId == normTenant).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<ComplianceCredentialView>> GetCredentialsAsync(
        string tenantId,
        string? contractorOrgId = null,
        CredentialStatus? status = null,
        CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var filter = Builders<CredentialDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<CredentialDoc>.Filter.Eq(x => x.ContractorOrgId, contractorOrgId.Trim().ToLowerInvariant());
        }
        if (status is not null)
        {
            filter &= Builders<CredentialDoc>.Filter.Eq(x => x.Status, status.Value);
        }
        var docs = await _credentials.Find(filter).SortByDescending(x => x.UpdatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<ComplianceCredentialView?> GetCredentialByIdAsync(string tenantId, Guid credentialId, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var doc = await _credentials.Find(x => x.Id == credentialId && x.TenantId == normTenant).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<GatePassTenantSummary> GetSummaryAsync(string tenantId, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var profiles = (int)await _profiles.CountDocumentsAsync(x => x.TenantId == normTenant, cancellationToken: ct).ConfigureAwait(false);
        var orgs = (int)await _orgs.CountDocumentsAsync(x => x.TenantId == normTenant, cancellationToken: ct).ConfigureAwait(false);
        var solos = (int)await _orgs.CountDocumentsAsync(x => x.TenantId == normTenant && x.IsIndependent, cancellationToken: ct).ConfigureAwait(false);
        var workers = (int)await _workers.CountDocumentsAsync(x => x.TenantId == normTenant, cancellationToken: ct).ConfigureAwait(false);
        var equipment = (int)await _equipment.CountDocumentsAsync(x => x.TenantId == normTenant, cancellationToken: ct).ConfigureAwait(false);
        var pending = (int)await _credentials.CountDocumentsAsync(x => x.TenantId == normTenant && x.Status == CredentialStatus.Submitted, cancellationToken: ct).ConfigureAwait(false);
        var approved = (int)await _credentials.CountDocumentsAsync(x => x.TenantId == normTenant && x.Status == CredentialStatus.Approved, cancellationToken: ct).ConfigureAwait(false);

        return new GatePassTenantSummary(normTenant, profiles, orgs, solos, workers, equipment, pending, approved);
    }

    public async Task<IReadOnlyList<GateLogEntryView>> GetGateLogsAsync(
        string tenantId,
        string? siteId = null,
        GateDirection? direction = null,
        RuleSubjectScope? subjectScope = null,
        string? subjectId = null,
        int limit = 200,
        CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var filter = Builders<GateLogDoc>.Filter.Eq(x => x.TenantId, normTenant);
        if (!string.IsNullOrWhiteSpace(siteId))
        {
            filter &= Builders<GateLogDoc>.Filter.Eq(x => x.SiteId, siteId.Trim().ToLowerInvariant());
        }

        if (direction is not null)
        {
            filter &= Builders<GateLogDoc>.Filter.Eq(x => x.Direction, direction.Value);
        }

        if (subjectScope is not null)
        {
            filter &= Builders<GateLogDoc>.Filter.Eq(x => x.SubjectScope, subjectScope.Value);
        }

        if (!string.IsNullOrWhiteSpace(subjectId))
        {
            filter &= Builders<GateLogDoc>.Filter.Eq(x => x.SubjectId, subjectId.Trim().ToLowerInvariant());
        }

        var query = _gateLogs
            .Find(filter)
            .Sort(Builders<GateLogDoc>.Sort.Descending(x => x.CheckedAtUtc).Descending(x => x.ChainVersion));

        if (limit > 0 && limit < int.MaxValue)
        {
            query = query.Limit(limit);
        }

        var docs = await query.ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<GateLogEntryView?> GetGateLogByScanIdAsync(string tenantId, Guid scanId, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var doc = await _gateLogs
            .Find(x => x.TenantId == normTenant && x.ScanId == scanId)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return doc?.ToView();
    }

    public async Task<IReadOnlyList<MusterEntryView>> GetMusterEntriesAsync(
        string tenantId,
        string? siteId = null,
        RuleSubjectScope? subjectScope = null,
        CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var filter = Builders<MusterDoc>.Filter.Eq(x => x.TenantId, normTenant)
            & Builders<MusterDoc>.Filter.Eq(x => x.IsOnSite, true);

        if (!string.IsNullOrWhiteSpace(siteId))
        {
            filter &= Builders<MusterDoc>.Filter.Eq(x => x.SiteId, siteId.Trim().ToLowerInvariant());
        }

        if (subjectScope is not null)
        {
            filter &= Builders<MusterDoc>.Filter.Eq(x => x.SubjectScope, subjectScope.Value);
        }

        var docs = await _muster
            .Find(filter)
            .SortByDescending(x => x.CheckedInAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }

    public async Task<IReadOnlyList<EquipmentPreUseCheckView>> GetEquipmentPreUseChecksAsync(
        string tenantId,
        Guid equipmentId,
        int limit = 50,
        CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var docs = await _equipmentChecks
            .Find(x => x.TenantId == normTenant && x.EquipmentId == equipmentId)
            .SortByDescending(x => x.InspectedAtUtc)
            .Limit(limit > 0 ? limit : 50)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return docs.Select(d => d.ToView()).ToList();
    }
}
