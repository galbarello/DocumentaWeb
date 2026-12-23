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

