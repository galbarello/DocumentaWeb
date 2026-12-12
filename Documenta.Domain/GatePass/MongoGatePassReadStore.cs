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
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public WorkerView ToView() =>
            new(Id, TenantId, ContractorOrgId, FullName, DocumentNumber, PhotoStorageKey,
                Status, BadgeVersion, AssignedProfileCodes, Waivers.Select(w => w.ToModel()).ToList(),
                Version, UpdatedAtUtc);
    }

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
        public int Version { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public EquipmentView ToView() =>
            new(Id, TenantId, ContractorOrgId, AssetCategory, SerialNumber, Label,
                Status, BadgeVersion, AssignedProfileCodes, Waivers.Select(w => w.ToModel()).ToList(),
                Version, UpdatedAtUtc);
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
    }

    public async Task ResetAsync(CancellationToken ct = default)
    {
        await _profiles.DeleteManyAsync(FilterDefinition<ProfileDoc>.Empty, ct).ConfigureAwait(false);
        await _orgs.DeleteManyAsync(FilterDefinition<ContractorOrgDoc>.Empty, ct).ConfigureAwait(false);
        await _workers.DeleteManyAsync(FilterDefinition<WorkerDoc>.Empty, ct).ConfigureAwait(false);
        await _equipment.DeleteManyAsync(FilterDefinition<EquipmentDoc>.Empty, ct).ConfigureAwait(false);
        await _credentials.DeleteManyAsync(FilterDefinition<CredentialDoc>.Empty, ct).ConfigureAwait(false);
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
        }

        Changed?.Invoke();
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
}
