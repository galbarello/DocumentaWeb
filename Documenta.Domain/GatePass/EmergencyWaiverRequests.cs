using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public enum EmergencyWaiverRequestStatus
{
    Pending = 0,
    Approved = 1,
    Denied = 2
}

public sealed record EmergencyWaiverRequest(
    Guid Id,
    string TenantId,
    string ContractorOrgId,
    Guid CredentialId,
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string SubjectLabel,
    string RuleCode,
    string RuleDisplayName,
    string RequestedByActorId,
    string RequestedByDisplayName,
    string? RequestedByPhone,
    string? RequestedLocale,
    int RequestedHours,
    string Reason,
    IReadOnlyList<string> PreCheckMismatches,
    EmergencyWaiverRequestStatus Status,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset? ResolvedAtUtc = null,
    string? ResolvedByActorId = null,
    string? ResolvedByDisplayName = null,
    string? ResolutionNote = null,
    DateTimeOffset? WaiverExpiresAtUtc = null);

public interface IEmergencyWaiverRequestStore
{
    Task CreateAsync(EmergencyWaiverRequest request, CancellationToken ct = default);

    Task<EmergencyWaiverRequest?> GetByIdAsync(string tenantId, Guid requestId, CancellationToken ct = default);

    Task<IReadOnlyList<EmergencyWaiverRequest>> GetByTenantAsync(
        string tenantId,
        EmergencyWaiverRequestStatus? status = null,
        string? contractorOrgId = null,
        CancellationToken ct = default);

    Task<EmergencyWaiverRequest?> FindPendingForCredentialAsync(
        string tenantId,
        Guid credentialId,
        CancellationToken ct = default);

    Task UpdateAsync(EmergencyWaiverRequest updated, CancellationToken ct = default);
}

public sealed class InMemoryEmergencyWaiverRequestStore : IEmergencyWaiverRequestStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, EmergencyWaiverRequest> _requests = [];

    public Task CreateAsync(EmergencyWaiverRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_lock)
        {
            _requests[request.Id] = request;
        }

        return Task.CompletedTask;
    }

    public Task<EmergencyWaiverRequest?> GetByIdAsync(string tenantId, Guid requestId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            return Task.FromResult(
                _requests.TryGetValue(requestId, out var r)
                && string.Equals(r.TenantId, normTenant, StringComparison.OrdinalIgnoreCase)
                    ? r
                    : null);
        }
    }

    public Task<IReadOnlyList<EmergencyWaiverRequest>> GetByTenantAsync(
        string tenantId,
        EmergencyWaiverRequestStatus? status = null,
        string? contractorOrgId = null,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normOrg = string.IsNullOrWhiteSpace(contractorOrgId)
            ? null
            : SlugNormalizer.Normalize(contractorOrgId);
        lock (_lock)
        {
            var list = _requests.Values
                .Where(r => string.Equals(r.TenantId, normTenant, StringComparison.OrdinalIgnoreCase))
                .Where(r => status is null || r.Status == status.Value)
                .Where(r => normOrg is null || string.Equals(r.ContractorOrgId, normOrg, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.RequestedAtUtc)
                .ToList();
            return Task.FromResult<IReadOnlyList<EmergencyWaiverRequest>>(list);
        }
    }

    public Task<EmergencyWaiverRequest?> FindPendingForCredentialAsync(
        string tenantId,
        Guid credentialId,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            var found = _requests.Values.FirstOrDefault(r =>
                string.Equals(r.TenantId, normTenant, StringComparison.OrdinalIgnoreCase)
                && r.CredentialId == credentialId
                && r.Status == EmergencyWaiverRequestStatus.Pending);
            return Task.FromResult<EmergencyWaiverRequest?>(found);
        }
    }

    public Task UpdateAsync(EmergencyWaiverRequest updated, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        lock (_lock)
        {
            _requests[updated.Id] = updated;
        }

        return Task.CompletedTask;
    }
}

public sealed class MongoEmergencyWaiverRequestStore(IMongoDatabase database) : IEmergencyWaiverRequestStore
{
    private readonly IMongoCollection<WaiverRequestDoc> _collection =
        database.GetCollection<WaiverRequestDoc>("gp_waiver_requests");
    private int _indexed;

    [BsonIgnoreExtraElements]
    private sealed class WaiverRequestDoc
    {
        [BsonId]
        [BsonRepresentation(BsonType.String)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        [BsonRepresentation(BsonType.String)]
        public Guid CredentialId { get; set; }
        public RuleSubjectScope SubjectScope { get; set; }
        public string SubjectId { get; set; } = string.Empty;
        public string SubjectLabel { get; set; } = string.Empty;
        public string RuleCode { get; set; } = string.Empty;
        public string RuleDisplayName { get; set; } = string.Empty;
        public string RequestedByActorId { get; set; } = string.Empty;
        public string RequestedByDisplayName { get; set; } = string.Empty;
        public string? RequestedByPhone { get; set; }
        public string? RequestedLocale { get; set; }
        public int RequestedHours { get; set; }
        public string Reason { get; set; } = string.Empty;
        public List<string> PreCheckMismatches { get; set; } = [];
        public EmergencyWaiverRequestStatus Status { get; set; }
        public DateTime RequestedAtUtc { get; set; }
        public DateTime? ResolvedAtUtc { get; set; }
        public string? ResolvedByActorId { get; set; }
        public string? ResolvedByDisplayName { get; set; }
        public string? ResolutionNote { get; set; }
        public DateTime? WaiverExpiresAtUtc { get; set; }
    }

    private async Task EnsureIndexesAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _indexed, 1) != 0)
        {
            return;
        }

        await _collection.Indexes.CreateManyAsync(
        [
            new CreateIndexModel<WaiverRequestDoc>(
                Builders<WaiverRequestDoc>.IndexKeys
                    .Ascending(d => d.TenantId)
                    .Ascending(d => d.Status)
                    .Descending(d => d.RequestedAtUtc)),
            new CreateIndexModel<WaiverRequestDoc>(
                Builders<WaiverRequestDoc>.IndexKeys
                    .Ascending(d => d.TenantId)
                    .Ascending(d => d.CredentialId))
        ], ct).ConfigureAwait(false);
    }

    public async Task CreateAsync(EmergencyWaiverRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureIndexesAsync(ct).ConfigureAwait(false);
        await _collection.InsertOneAsync(ToDoc(request), cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<EmergencyWaiverRequest?> GetByIdAsync(string tenantId, Guid requestId, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var doc = await _collection.Find(d => d.Id == requestId && d.TenantId == normTenant)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null ? null : FromDoc(doc);
    }

    public async Task<IReadOnlyList<EmergencyWaiverRequest>> GetByTenantAsync(
        string tenantId,
        EmergencyWaiverRequestStatus? status = null,
        string? contractorOrgId = null,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var filter = Builders<WaiverRequestDoc>.Filter.Eq(d => d.TenantId, normTenant);
        if (status is not null)
        {
            filter &= Builders<WaiverRequestDoc>.Filter.Eq(d => d.Status, status.Value);
        }

        if (!string.IsNullOrWhiteSpace(contractorOrgId))
        {
            filter &= Builders<WaiverRequestDoc>.Filter.Eq(
                d => d.ContractorOrgId,
                SlugNormalizer.Normalize(contractorOrgId));
        }

        var docs = await _collection.Find(filter)
            .SortByDescending(d => d.RequestedAtUtc)
            .ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(FromDoc).ToList();
    }

    public async Task<EmergencyWaiverRequest?> FindPendingForCredentialAsync(
        string tenantId,
        Guid credentialId,
        CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var doc = await _collection.Find(d =>
                d.TenantId == normTenant
                && d.CredentialId == credentialId
                && d.Status == EmergencyWaiverRequestStatus.Pending)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null ? null : FromDoc(doc);
    }

    public async Task UpdateAsync(EmergencyWaiverRequest updated, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        await _collection.ReplaceOneAsync(
            d => d.Id == updated.Id && d.TenantId == updated.TenantId,
            ToDoc(updated),
            cancellationToken: ct).ConfigureAwait(false);
    }

    private static WaiverRequestDoc ToDoc(EmergencyWaiverRequest r) => new()
    {
        Id = r.Id,
        TenantId = r.TenantId,
        ContractorOrgId = r.ContractorOrgId,
        CredentialId = r.CredentialId,
        SubjectScope = r.SubjectScope,
        SubjectId = r.SubjectId,
        SubjectLabel = r.SubjectLabel,
        RuleCode = r.RuleCode,
        RuleDisplayName = r.RuleDisplayName,
        RequestedByActorId = r.RequestedByActorId,
        RequestedByDisplayName = r.RequestedByDisplayName,
        RequestedByPhone = r.RequestedByPhone,
        RequestedLocale = r.RequestedLocale,
        RequestedHours = r.RequestedHours,
        Reason = r.Reason,
        PreCheckMismatches = r.PreCheckMismatches.ToList(),
        Status = r.Status,
        RequestedAtUtc = r.RequestedAtUtc.UtcDateTime,
        ResolvedAtUtc = r.ResolvedAtUtc?.UtcDateTime,
        ResolvedByActorId = r.ResolvedByActorId,
        ResolvedByDisplayName = r.ResolvedByDisplayName,
        ResolutionNote = r.ResolutionNote,
        WaiverExpiresAtUtc = r.WaiverExpiresAtUtc?.UtcDateTime
    };

    private static EmergencyWaiverRequest FromDoc(WaiverRequestDoc d) => new(
        Id: d.Id,
        TenantId: d.TenantId,
        ContractorOrgId: d.ContractorOrgId,
        CredentialId: d.CredentialId,
        SubjectScope: d.SubjectScope,
        SubjectId: d.SubjectId,
        SubjectLabel: d.SubjectLabel,
        RuleCode: d.RuleCode,
        RuleDisplayName: d.RuleDisplayName,
        RequestedByActorId: d.RequestedByActorId,
        RequestedByDisplayName: d.RequestedByDisplayName,
        RequestedByPhone: d.RequestedByPhone,
        RequestedLocale: d.RequestedLocale,
        RequestedHours: d.RequestedHours,
        Reason: d.Reason,
        PreCheckMismatches: d.PreCheckMismatches,
        Status: d.Status,
        RequestedAtUtc: new DateTimeOffset(DateTime.SpecifyKind(d.RequestedAtUtc, DateTimeKind.Utc)),
        ResolvedAtUtc: d.ResolvedAtUtc is { } ra ? new DateTimeOffset(DateTime.SpecifyKind(ra, DateTimeKind.Utc)) : null,
        ResolvedByActorId: d.ResolvedByActorId,
        ResolvedByDisplayName: d.ResolvedByDisplayName,
        ResolutionNote: d.ResolutionNote,
        WaiverExpiresAtUtc: d.WaiverExpiresAtUtc is { } we ? new DateTimeOffset(DateTime.SpecifyKind(we, DateTimeKind.Utc)) : null);
}

/// <summary>
/// Orchestrates 1-tap emergency waiver escalations (up to 72h) from WhatsApp or portal while preserving
/// strict HostAdmin four-eyes sovereignty over <see cref="GrantWorkerWaiverCommand"/> and <see cref="GrantEquipmentWaiverCommand"/>.
/// </summary>
public sealed class EmergencyWaiverEscalationService(
    IEmergencyWaiverRequestStore store,
    IGatePassReadStore readStore,
    ISender commandBus,
    INotificationDispatcher notifications,
    TenantGovernanceAuditRecorder? auditRecorder = null)
{
    public const int MaxWaiverHours = 72;

    public async Task<EmergencyWaiverRequest> RequestAsync(
        string tenantId,
        string contractorOrgId,
        Guid credentialId,
        RuleSubjectScope subjectScope,
        string subjectId,
        string subjectLabel,
        string ruleCode,
        string ruleDisplayName,
        IReadOnlyList<string> preCheckMismatches,
        string? reason,
        TenantActorContext actor,
        int requestedHours = MaxWaiverHours,
        string? requestedByPhone = null,
        string? requestedLocale = null,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normOrg = SlugNormalizer.Normalize(contractorOrgId);
        TenantAuthorizationGuard.EnsureTenantAccess(actor, normTenant);

        if (requestedHours < 1 || requestedHours > MaxWaiverHours)
        {
            throw DomainError.Named(
                "invalid-waiver-duration",
                $"Emergency waiver duration must be between 1 and {MaxWaiverHours} hours.");
        }

        var existing = await store.FindPendingForCredentialAsync(normTenant, credentialId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var cleanMismatches = preCheckMismatches
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Take(5)
            .ToList();
        var effectiveReason = !string.IsNullOrWhiteSpace(reason)
            ? reason.Trim()
            : cleanMismatches.Count > 0
                ? $"Borderline pre-check escalation: {string.Join("; ", cleanMismatches)}"
                : "Urgent gate-line 72h emergency waiver escalation.";

        var request = new EmergencyWaiverRequest(
            Id: Guid.NewGuid(),
            TenantId: normTenant,
            ContractorOrgId: normOrg,
            CredentialId: credentialId,
            SubjectScope: subjectScope,
            SubjectId: subjectId,
            SubjectLabel: string.IsNullOrWhiteSpace(subjectLabel) ? subjectId : subjectLabel.Trim(),
            RuleCode: ruleCode.Trim(),
            RuleDisplayName: string.IsNullOrWhiteSpace(ruleDisplayName) ? ruleCode.Trim() : ruleDisplayName.Trim(),
            RequestedByActorId: actor.ActorId,
            RequestedByDisplayName: actor.DisplayName,
            RequestedByPhone: string.IsNullOrWhiteSpace(requestedByPhone) ? null : requestedByPhone.Trim(),
            RequestedLocale: string.IsNullOrWhiteSpace(requestedLocale) ? null : requestedLocale.Trim(),
            RequestedHours: requestedHours,
            Reason: effectiveReason,
            PreCheckMismatches: cleanMismatches,
            Status: EmergencyWaiverRequestStatus.Pending,
            RequestedAtUtc: now);

        await store.CreateAsync(request, ct).ConfigureAwait(false);

        if (auditRecorder is not null)
        {
            await auditRecorder.RecordAsync(normTenant, new EmergencyWaiverRequestedEvent
            {
                TenantId = normTenant,
                OccurredAtUtc = now,
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                RequestId = request.Id,
                CredentialId = request.CredentialId,
                ContractorOrgId = request.ContractorOrgId,
                SubjectScope = request.SubjectScope,
                SubjectId = request.SubjectId,
                RuleCode = request.RuleCode,
                RequestedHours = request.RequestedHours,
                Reason = request.Reason,
                RequestedByPhone = request.RequestedByPhone
            }, ct).ConfigureAwait(false);
        }

        var metadata = new Dictionary<string, string>
        {
            ["waiverRequestId"] = request.Id.ToString(),
            ["credentialId"] = request.CredentialId.ToString(),
            ["ruleCode"] = request.RuleCode,
            ["subjectScope"] = request.SubjectScope.ToString(),
            ["requestedHours"] = request.RequestedHours.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(request.RequestedByPhone))
        {
            metadata["whatsappPhone"] = request.RequestedByPhone;
        }

        await notifications.DispatchAsync(new NotificationPayload(
            NotificationId: Guid.NewGuid(),
            TenantId: normTenant,
            EventType: NotificationEventType.EmergencyWaiverRequested,
            Title: $"72h Emergency Waiver Requested ({request.RuleCode})",
            Message: $"{request.RequestedByDisplayName} requested a {request.RequestedHours}h waiver for {request.SubjectLabel} ({request.RuleDisplayName}): {request.Reason}",
            SubjectId: request.SubjectId,
            ContractorOrgId: request.ContractorOrgId,
            Metadata: metadata,
            OccurredAtUtc: now), ct).ConfigureAwait(false);

        return request;
    }

    public async Task<EmergencyWaiverRequest> ApproveAsync(
        string tenantId,
        Guid requestId,
        TenantActorContext actor,
        int? durationHours = null,
        string? justification = null,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normTenant = SlugNormalizer.Normalize(tenantId);
        EnsureCanResolve(actor, normTenant);

        var current = await store.GetByIdAsync(normTenant, requestId, ct).ConfigureAwait(false)
            ?? throw DomainError.Named("waiver-request-not-found", $"Emergency waiver request '{requestId}' was not found.");
        if (current.Status != EmergencyWaiverRequestStatus.Pending)
        {
            throw DomainError.Named("waiver-request-already-resolved", "Emergency waiver request has already been resolved.");
        }

        var hours = durationHours ?? current.RequestedHours;
        if (hours < 1 || hours > MaxWaiverHours)
        {
            throw DomainError.Named(
                "invalid-waiver-duration",
                $"Emergency waiver duration must be between 1 and {MaxWaiverHours} hours.");
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var expiresAtUtc = now.AddHours(hours);
        var auditJustification = string.IsNullOrWhiteSpace(justification)
            ? $"Approved {hours}h emergency escalation (req {current.Id.ToString("N")[..8]}): {current.Reason}"
            : justification.Trim();

        await ApplyWaiverCommandsAsync(current, expiresAtUtc, auditJustification, actor, ct).ConfigureAwait(false);

        var updated = current with
        {
            Status = EmergencyWaiverRequestStatus.Approved,
            ResolvedAtUtc = now,
            ResolvedByActorId = actor.ActorId,
            ResolvedByDisplayName = actor.DisplayName,
            ResolutionNote = auditJustification,
            WaiverExpiresAtUtc = expiresAtUtc
        };
        await store.UpdateAsync(updated, ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(updated.RequestedByPhone))
        {
            await notifications.DispatchAsync(new NotificationPayload(
                NotificationId: Guid.NewGuid(),
                TenantId: normTenant,
                EventType: NotificationEventType.EmergencyWaiverGranted,
                Title: $"Emergency Waiver Approved ({updated.RuleCode})",
                Message: $"72h emergency waiver approved for {updated.SubjectLabel} ({updated.RuleDisplayName}) until {expiresAtUtc:yyyy-MM-dd HH:mm} UTC.",
                SubjectId: updated.SubjectId,
                ContractorOrgId: updated.ContractorOrgId,
                Metadata: BuildResolutionMetadata(updated, expiresAtUtc),
                OccurredAtUtc: now), ct).ConfigureAwait(false);
        }

        return updated;
    }

    public async Task<EmergencyWaiverRequest> DenyAsync(
        string tenantId,
        Guid requestId,
        string reason,
        TenantActorContext actor,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normTenant = SlugNormalizer.Normalize(tenantId);
        EnsureCanResolve(actor, normTenant);

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw DomainError.Named("waiver-denial-reason-required", "A denial reason is required.");
        }

        var current = await store.GetByIdAsync(normTenant, requestId, ct).ConfigureAwait(false)
            ?? throw DomainError.Named("waiver-request-not-found", $"Emergency waiver request '{requestId}' was not found.");
        if (current.Status != EmergencyWaiverRequestStatus.Pending)
        {
            throw DomainError.Named("waiver-request-already-resolved", "Emergency waiver request has already been resolved.");
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var updated = current with
        {
            Status = EmergencyWaiverRequestStatus.Denied,
            ResolvedAtUtc = now,
            ResolvedByActorId = actor.ActorId,
            ResolvedByDisplayName = actor.DisplayName,
            ResolutionNote = reason.Trim()
        };
        await store.UpdateAsync(updated, ct).ConfigureAwait(false);

        if (auditRecorder is not null)
        {
            await auditRecorder.RecordAsync(normTenant, new EmergencyWaiverDeniedEvent
            {
                TenantId = normTenant,
                OccurredAtUtc = now,
                ActorId = actor.ActorId,
                ActorDisplayName = actor.DisplayName,
                RequestId = updated.Id,
                CredentialId = updated.CredentialId,
                ContractorOrgId = updated.ContractorOrgId,
                SubjectId = updated.SubjectId,
                RuleCode = updated.RuleCode,
                Reason = updated.ResolutionNote ?? reason.Trim()
            }, ct).ConfigureAwait(false);
        }

        await notifications.DispatchAsync(new NotificationPayload(
            NotificationId: Guid.NewGuid(),
            TenantId: normTenant,
            EventType: NotificationEventType.EmergencyWaiverDenied,
            Title: $"Emergency Waiver Denied ({updated.RuleCode})",
            Message: $"Emergency waiver denied for {updated.SubjectLabel} ({updated.RuleDisplayName}): {updated.ResolutionNote}",
            SubjectId: updated.SubjectId,
            ContractorOrgId: updated.ContractorOrgId,
            Metadata: BuildResolutionMetadata(updated, null),
            OccurredAtUtc: now), ct).ConfigureAwait(false);

        return updated;
    }

    private async Task ApplyWaiverCommandsAsync(
        EmergencyWaiverRequest req,
        DateTimeOffset expiresAtUtc,
        string justification,
        TenantActorContext actor,
        CancellationToken ct)
    {
        if (req.SubjectScope == RuleSubjectScope.Worker)
        {
            if (!Guid.TryParse(req.SubjectId, out var workerId))
            {
                throw DomainError.Named("invalid-waiver-subject", $"Invalid worker subject id '{req.SubjectId}'.");
            }

            var worker = await readStore.GetWorkerByIdAsync(req.TenantId, workerId, ct).ConfigureAwait(false)
                ?? throw DomainError.Named("waiver-subject-not-found", $"Worker '{workerId}' was not found.");
            await commandBus.SendAsync(new GrantWorkerWaiverCommand(
                workerId, req.TenantId, worker.Version, req.RuleCode, expiresAtUtc, justification, actor), ct).ConfigureAwait(false);
            return;
        }

        if (req.SubjectScope == RuleSubjectScope.Equipment)
        {
            if (!Guid.TryParse(req.SubjectId, out var equipmentId))
            {
                throw DomainError.Named("invalid-waiver-subject", $"Invalid equipment subject id '{req.SubjectId}'.");
            }

            var equipment = await readStore.GetEquipmentByIdAsync(req.TenantId, equipmentId, ct).ConfigureAwait(false)
                ?? throw DomainError.Named("waiver-subject-not-found", $"Equipment '{equipmentId}' was not found.");
            await commandBus.SendAsync(new GrantEquipmentWaiverCommand(
                equipmentId, req.TenantId, equipment.Version, req.RuleCode, expiresAtUtc, justification, actor), ct).ConfigureAwait(false);
            return;
        }

        // ContractorOrg scope: apply temporary waiver to active workers under the contractor org so gate clearance unblocks.
        var workers = await readStore.GetWorkersAsync(req.TenantId, req.ContractorOrgId, ct).ConfigureAwait(false);
        foreach (var worker in workers.Where(w => w.Status == SubjectStatus.Active))
        {
            await commandBus.SendAsync(new GrantWorkerWaiverCommand(
                worker.Id, req.TenantId, worker.Version, req.RuleCode, expiresAtUtc, justification, actor), ct).ConfigureAwait(false);
        }
    }

    private static void EnsureCanResolve(TenantActorContext actor, string normTenant)
    {
        TenantAuthorizationGuard.EnsureTenantAccess(actor, normTenant);
        if (!actor.CanManageHostTenant(normTenant))
        {
            throw DomainError.Named(
                "forbidden-waiver-role",
                "Only HostAdmin or PlatformAdmin actors may approve or deny emergency waiver requests.");
        }
    }

    private static Dictionary<string, string> BuildResolutionMetadata(
        EmergencyWaiverRequest req,
        DateTimeOffset? expiresAtUtc)
    {
        var meta = new Dictionary<string, string>
        {
            ["waiverRequestId"] = req.Id.ToString(),
            ["credentialId"] = req.CredentialId.ToString(),
            ["ruleCode"] = req.RuleCode,
            ["status"] = req.Status.ToString()
        };
        if (!string.IsNullOrWhiteSpace(req.RequestedByPhone))
        {
            meta["whatsappPhone"] = req.RequestedByPhone;
        }

        if (!string.IsNullOrWhiteSpace(req.RequestedLocale))
        {
            meta["locale"] = req.RequestedLocale;
        }

        if (expiresAtUtc is not null)
        {
            meta["waiverExpiresAtUtc"] = expiresAtUtc.Value.ToString("O");
        }

        return meta;
    }
}
