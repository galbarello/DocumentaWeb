using System.Collections.Concurrent;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Web;

/// <summary>
/// Phone to contractor link. <see cref="WorkerId"/> non-null means a subject-locked worker phone
/// (can only submit evidence for that worker); null means a contractor-admin phone (org-scoped).
/// </summary>
public sealed record WhatsAppContactLink(
    string Phone,
    string TenantId,
    string ContractorOrgId,
    string Locale,
    bool Revoked = false,
    string? WorkerId = null);

/// <summary>Persistence seam for phone to contractor links.</summary>
public interface IWhatsAppContactStore
{
    Task SaveAsync(WhatsAppContactLink link, CancellationToken ct = default);

    Task<WhatsAppContactLink?> FindAsync(string normalizedPhone, CancellationToken ct = default);

    Task<IReadOnlyList<WhatsAppContactLink>> FindActiveByOrgAsync(string tenantId, string contractorOrgId, CancellationToken ct = default);
}

public sealed class InMemoryWhatsAppContactStore : IWhatsAppContactStore
{
    private readonly ConcurrentDictionary<string, WhatsAppContactLink> _links = new(StringComparer.Ordinal);

    public Task SaveAsync(WhatsAppContactLink link, CancellationToken ct = default)
    {
        _links[link.Phone] = link;
        return Task.CompletedTask;
    }

    public Task<WhatsAppContactLink?> FindAsync(string normalizedPhone, CancellationToken ct = default) =>
        Task.FromResult(_links.TryGetValue(normalizedPhone, out var l) ? l : null);

    public Task<IReadOnlyList<WhatsAppContactLink>> FindActiveByOrgAsync(string tenantId, string contractorOrgId, CancellationToken ct = default)
    {
        IReadOnlyList<WhatsAppContactLink> list = _links.Values
            .Where(l => !l.Revoked
                && string.Equals(l.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(l.ContractorOrgId, contractorOrgId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return Task.FromResult(list);
    }
}

public sealed class MongoWhatsAppContactStore(IMongoDatabase database) : IWhatsAppContactStore
{
    private readonly IMongoCollection<ContactDoc> _collection = database.GetCollection<ContactDoc>("gp_whatsapp_contacts");

    [BsonIgnoreExtraElements]
    private sealed class ContactDoc
    {
        [BsonId]
        public string Phone { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string ContractorOrgId { get; set; } = string.Empty;
        public string Locale { get; set; } = "es";
        public bool Revoked { get; set; }
        public string? WorkerId { get; set; }
    }

    public Task SaveAsync(WhatsAppContactLink link, CancellationToken ct = default) =>
        _collection.ReplaceOneAsync(
            d => d.Phone == link.Phone,
            new ContactDoc
            {
                Phone = link.Phone,
                TenantId = link.TenantId,
                ContractorOrgId = link.ContractorOrgId,
                Locale = link.Locale,
                Revoked = link.Revoked,
                WorkerId = link.WorkerId
            },
            new ReplaceOptions { IsUpsert = true },
            ct);

    public async Task<WhatsAppContactLink?> FindAsync(string normalizedPhone, CancellationToken ct = default)
    {
        var doc = await _collection.Find(d => d.Phone == normalizedPhone).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null
            ? null
            : new WhatsAppContactLink(doc.Phone, doc.TenantId, doc.ContractorOrgId, doc.Locale, doc.Revoked, doc.WorkerId);
    }

    public async Task<IReadOnlyList<WhatsAppContactLink>> FindActiveByOrgAsync(string tenantId, string contractorOrgId, CancellationToken ct = default)
    {
        var docs = await _collection
            .Find(d => !d.Revoked && d.TenantId == tenantId && d.ContractorOrgId == contractorOrgId)
            .ToListAsync(ct).ConfigureAwait(false);
        return docs
            .Select(doc => new WhatsAppContactLink(doc.Phone, doc.TenantId, doc.ContractorOrgId, doc.Locale, doc.Revoked, doc.WorkerId))
            .ToList();
    }
}

/// <summary>Phone to contractor directory backed by <see cref="IWhatsAppContactStore"/> (Mongo in production).</summary>
public sealed class WhatsAppContactDirectory(IWhatsAppContactStore store)
{
    public static string NormalizePhone(string? phone) =>
        new((phone ?? string.Empty).Where(char.IsDigit).ToArray());

    public async Task<WhatsAppContactLink> LinkAsync(
        string phone,
        string tenantId,
        string contractorOrgId,
        string? locale,
        string? workerId = null,
        CancellationToken ct = default)
    {
        var link = new WhatsAppContactLink(
            NormalizePhone(phone), tenantId, contractorOrgId, NormalizeLocale(locale), false,
            string.IsNullOrWhiteSpace(workerId) ? null : workerId.Trim());
        await store.SaveAsync(link, ct).ConfigureAwait(false);
        return link;
    }

    /// <summary>Returns the link including revoked ones.</summary>
    public Task<WhatsAppContactLink?> FindAsync(string phone, CancellationToken ct = default) =>
        store.FindAsync(NormalizePhone(phone), ct);

    /// <summary>Returns the link only when it is not revoked.</summary>
    public async Task<WhatsAppContactLink?> FindActiveAsync(string phone, CancellationToken ct = default)
    {
        var link = await FindAsync(phone, ct).ConfigureAwait(false);
        return link is { Revoked: false } ? link : null;
    }

    public Task<IReadOnlyList<WhatsAppContactLink>> FindActiveForOrgAsync(string tenantId, string contractorOrgId, CancellationToken ct = default) =>
        store.FindActiveByOrgAsync(tenantId, contractorOrgId, ct);

    /// <summary>Revokes a link that belongs to the given tenant and contractor org. Returns false when not found.</summary>
    public async Task<bool> RevokeAsync(string phone, string tenantId, string contractorOrgId, CancellationToken ct = default)
    {
        var link = await FindAsync(phone, ct).ConfigureAwait(false);
        if (link is null
            || !string.Equals(link.TenantId, tenantId, StringComparison.Ordinal)
            || !string.Equals(link.ContractorOrgId, contractorOrgId, StringComparison.Ordinal))
        {
            return false;
        }

        await store.SaveAsync(link with { Revoked = true }, ct).ConfigureAwait(false);
        return true;
    }

    public static string NormalizeLocale(string? locale)
    {
        var l = (locale ?? "es").Trim().ToLowerInvariant();
        return l.StartsWith("pt", StringComparison.Ordinal) ? "pt" : l.StartsWith("en", StringComparison.Ordinal) ? "en" : "es";
    }
}
