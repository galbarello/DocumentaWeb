using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Web;

public enum WhatsAppSessionStep
{
    AwaitingHintConfirm = 0,
    AwaitingRule = 1,
    AwaitingSubject = 2,
    AwaitingDates = 3,
    AwaitingWaiverEscalation = 4
}

public sealed record WhatsAppRuleOption(
    string RuleCode,
    string DisplayName,
    RuleSubjectScope AppliesTo,
    bool RequiresExpiryDate,
    RulePeriodicity Periodicity,
    bool IsPending);

public sealed record WhatsAppSubjectOption(
    string SubjectId,
    string Label,
    string Code);

public sealed record WhatsAppIngestSession(
    string Phone,
    string TenantId,
    string ContractorOrgId,
    string Locale,
    WhatsAppSessionStep Step,
    string StorageKey,
    string Sha256Hex,
    string FileName,
    string ContentType,
    IReadOnlyList<WhatsAppRuleOption> RuleOptions,
    WhatsAppRuleOption? SelectedRule,
    IReadOnlyList<WhatsAppSubjectOption> SubjectOptions,
    string? SelectedSubjectId,
    string? SelectedSubjectLabel,
    string? DetectedPolicyNumber,
    DateTimeOffset? DetectedExpiryUtc,
    string? DetectedPeriod,
    int InvalidAttempts,
    DateTimeOffset ExpiresAtUtc,
    Guid? SubmittedCredentialId = null,
    IReadOnlyList<string>? PreCheckMismatches = null);

public interface IWhatsAppSessionStore
{
    Task SaveAsync(WhatsAppIngestSession session, CancellationToken ct = default);

    Task<WhatsAppIngestSession?> GetAsync(string normalizedPhone, CancellationToken ct = default);

    Task DeleteAsync(string normalizedPhone, CancellationToken ct = default);
}

public sealed class InMemoryWhatsAppSessionStore : IWhatsAppSessionStore
{
    private readonly ConcurrentDictionary<string, WhatsAppIngestSession> _sessions = new(StringComparer.Ordinal);

    public Task SaveAsync(WhatsAppIngestSession session, CancellationToken ct = default)
    {
        _sessions[session.Phone] = session;
        return Task.CompletedTask;
    }

    public Task<WhatsAppIngestSession?> GetAsync(string normalizedPhone, CancellationToken ct = default) =>
        Task.FromResult(_sessions.TryGetValue(normalizedPhone, out var s) ? s : null);

    public Task DeleteAsync(string normalizedPhone, CancellationToken ct = default)
    {
        _sessions.TryRemove(normalizedPhone, out _);
        return Task.CompletedTask;
    }
}

public sealed class MongoWhatsAppSessionStore(IMongoDatabase database) : IWhatsAppSessionStore
{
    private readonly IMongoCollection<SessionDoc> _collection = database.GetCollection<SessionDoc>("gp_whatsapp_sessions");
    private int _indexed;

    [BsonIgnoreExtraElements]
    private sealed class SessionDoc
    {
        [BsonId]
        public string Phone { get; set; } = string.Empty;
        public string PayloadJson { get; set; } = string.Empty;
        public DateTime ExpiresAtUtc { get; set; }
    }

    public async Task SaveAsync(WhatsAppIngestSession session, CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _indexed, 1) == 0)
        {
            await _collection.Indexes.CreateOneAsync(
                new CreateIndexModel<SessionDoc>(
                    Builders<SessionDoc>.IndexKeys.Ascending(d => d.ExpiresAtUtc),
                    new CreateIndexOptions { ExpireAfter = TimeSpan.Zero }),
                cancellationToken: ct).ConfigureAwait(false);
        }

        var doc = new SessionDoc
        {
            Phone = session.Phone,
            PayloadJson = System.Text.Json.JsonSerializer.Serialize(session),
            ExpiresAtUtc = session.ExpiresAtUtc.UtcDateTime
        };
        await _collection.ReplaceOneAsync(d => d.Phone == session.Phone, doc, new ReplaceOptions { IsUpsert = true }, ct).ConfigureAwait(false);
    }

    public async Task<WhatsAppIngestSession?> GetAsync(string normalizedPhone, CancellationToken ct = default)
    {
        var doc = await _collection.Find(d => d.Phone == normalizedPhone).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null ? null : System.Text.Json.JsonSerializer.Deserialize<WhatsAppIngestSession>(doc.PayloadJson);
    }

    public Task DeleteAsync(string normalizedPhone, CancellationToken ct = default) =>
        _collection.DeleteOneAsync(d => d.Phone == normalizedPhone, ct);
}

/// <summary>
/// Builds a least-privilege, org-scoped (or worker-locked) submit-only actor for WhatsApp submissions.
/// </summary>
public static class WhatsAppActorFactory
{
    public static TenantActorContext CreateActor(WhatsAppContactLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(link.Phone)))[..12].ToLowerInvariant();
        var masked = link.Phone.Length >= 6
            ? $"+{link.Phone[..2]}…{link.Phone[^4..]}"
            : "+***";

        var isWorkerLocked = !string.IsNullOrWhiteSpace(link.WorkerId);
        var role = isWorkerLocked ? GatePassRole.ContractorWorker : GatePassRole.ContractorAdmin;
        var actorId = isWorkerLocked ? $"whatsapp:{hash}:worker:{link.WorkerId}" : $"whatsapp:{hash}";

        return new TenantActorContext(
            ActorId: actorId,
            DisplayName: $"WhatsApp {masked}",
            TenantId: null,
            ContractorOrgId: link.ContractorOrgId,
            AssignedSiteId: null,
            AuthorizedTenantIds: [link.TenantId],
            Roles: new HashSet<GatePassRole> { role });
    }
}
