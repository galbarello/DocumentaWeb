using Documenta.Infrastructure.Normalization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public sealed class MongoPackageCatalogStore(IMongoDatabase database) : IPackageCatalogStore
{
    private readonly IMongoCollection<PackageDoc> _collection = database.GetCollection<PackageDoc>("gp_package_catalog");
    private int _seeded;

    [BsonIgnoreExtraElements]
    private sealed class PackageDoc
    {
        [BsonId]
        public string Sku { get; set; } = string.Empty;
        public PackageKind Kind { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public decimal MonthlyPriceUsd { get; set; }
        public List<EntitlementFeature> Features { get; set; } = [];
        public int MaxSites { get; set; }
        public int MaxActiveSubjects { get; set; }
        public int MaxMonthlyOcrDocs { get; set; }
        public int MaxMonthlyWhatsAppConvs { get; set; }
        public int? DefaultPilotDays { get; set; }
        public bool IsActive { get; set; } = true;
        public int CatalogVersion { get; set; } = 1;
        public DateTime? UpdatedAtUtc { get; set; }
        public string UpdatedByActorId { get; set; } = "system";
    }

    private async Task EnsureSeededAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _seeded, 1) != 0)
        {
            return;
        }

        foreach (var pkg in DefaultPackageCatalog.All)
        {
            var existing = await _collection.Find(d => d.Sku == pkg.Sku).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (existing is null)
            {
                await _collection.InsertOneAsync(ToDoc(pkg), cancellationToken: ct).ConfigureAwait(false);
            }
        }
    }

    public async Task<IReadOnlyList<PackageDefinition>> GetAllAsync(CancellationToken ct = default)
    {
        await EnsureSeededAsync(ct).ConfigureAwait(false);
        var docs = await _collection.Find(Builders<PackageDoc>.Filter.Empty).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(FromDoc).OrderBy(p => p.Kind).ThenBy(p => p.MonthlyPriceUsd).ToList();
    }

    public async Task<PackageDefinition?> GetBySkuAsync(string sku, CancellationToken ct = default)
    {
        await EnsureSeededAsync(ct).ConfigureAwait(false);
        var norm = SlugNormalizer.Normalize(sku);
        var doc = await _collection.Find(d => d.Sku == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null ? null : FromDoc(doc);
    }

    public async Task UpsertAsync(PackageDefinition package, CancellationToken ct = default)
    {
        await EnsureSeededAsync(ct).ConfigureAwait(false);
        var norm = SlugNormalizer.Normalize(package.Sku);
        await _collection.ReplaceOneAsync(
            d => d.Sku == norm,
            ToDoc(package with { Sku = norm }),
            new ReplaceOptions { IsUpsert = true },
            ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(string sku, CancellationToken ct = default)
    {
        await EnsureSeededAsync(ct).ConfigureAwait(false);
        var norm = SlugNormalizer.Normalize(sku);
        var result = await _collection.DeleteOneAsync(d => d.Sku == norm, ct).ConfigureAwait(false);
        return result.DeletedCount > 0;
    }

    private static PackageDoc ToDoc(PackageDefinition p) => new()
    {
        Sku = p.Sku,
        Kind = p.Kind,
        DisplayName = p.DisplayName,
        MonthlyPriceUsd = p.MonthlyPriceUsd,
        Features = p.Features.ToList(),
        MaxSites = p.Quotas.MaxSites,
        MaxActiveSubjects = p.Quotas.MaxActiveSubjects,
        MaxMonthlyOcrDocs = p.Quotas.MaxMonthlyOcrDocs,
        MaxMonthlyWhatsAppConvs = p.Quotas.MaxMonthlyWhatsAppConvs,
        DefaultPilotDays = p.DefaultPilotDays,
        IsActive = p.IsActive,
        CatalogVersion = p.CatalogVersion,
        UpdatedAtUtc = p.UpdatedAtUtc?.UtcDateTime,
        UpdatedByActorId = p.UpdatedByActorId
    };

    private static PackageDefinition FromDoc(PackageDoc d) => new(
        Sku: d.Sku,
        Kind: d.Kind,
        DisplayName: d.DisplayName,
        MonthlyPriceUsd: d.MonthlyPriceUsd,
        Features: new HashSet<EntitlementFeature>(d.Features),
        Quotas: new QuotaLimits(d.MaxSites, d.MaxActiveSubjects, d.MaxMonthlyOcrDocs, d.MaxMonthlyWhatsAppConvs),
        DefaultPilotDays: d.DefaultPilotDays,
        IsActive: d.IsActive,
        CatalogVersion: d.CatalogVersion,
        UpdatedAtUtc: d.UpdatedAtUtc is { } dt ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)) : null,
        UpdatedByActorId: d.UpdatedByActorId);
}

public sealed class MongoTenantEntitlementStore(IMongoDatabase database) : ITenantEntitlementStore
{
    private readonly IMongoCollection<AssignmentDoc> _collection = database.GetCollection<AssignmentDoc>("gp_entitlements");

    [BsonIgnoreExtraElements]
    private sealed class AssignmentDoc
    {
        [BsonId]
        public string TenantId { get; set; } = string.Empty;
        public string PlanSku { get; set; } = DefaultPackageCatalog.GrowthSku;
        public List<string> AddOnSkus { get; set; } = [];
        public List<EntitlementFeature>? EnabledFeatureOverrides { get; set; }
        public List<EntitlementFeature>? DisabledFeatureOverrides { get; set; }
        public int? MaxSitesOverride { get; set; }
        public int? MaxActiveSubjectsOverride { get; set; }
        public int? MaxMonthlyOcrDocsOverride { get; set; }
        public int? MaxMonthlyWhatsAppConvsOverride { get; set; }
        public DateTime? PilotExpiresAtUtc { get; set; }
        public int? PinnedCatalogVersion { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public string UpdatedByActorId { get; set; } = "system";
    }

    public async Task<IReadOnlyList<TenantEntitlementAssignment>> GetAllAsync(CancellationToken ct = default)
    {
        var docs = await _collection.Find(Builders<AssignmentDoc>.Filter.Empty).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(FromDoc).OrderBy(a => a.TenantId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<TenantEntitlementAssignment?> GetAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var doc = await _collection.Find(d => d.TenantId == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null ? null : FromDoc(doc);
    }

    private static TenantEntitlementAssignment FromDoc(AssignmentDoc doc)
    {
        QuotaLimits? quotaOverride = doc.MaxSitesOverride is not null
            && doc.MaxActiveSubjectsOverride is not null
            && doc.MaxMonthlyOcrDocsOverride is not null
            && doc.MaxMonthlyWhatsAppConvsOverride is not null
            ? new QuotaLimits(
                doc.MaxSitesOverride.Value,
                doc.MaxActiveSubjectsOverride.Value,
                doc.MaxMonthlyOcrDocsOverride.Value,
                doc.MaxMonthlyWhatsAppConvsOverride.Value)
            : null;

        return new TenantEntitlementAssignment(
            TenantId: doc.TenantId,
            PlanSku: doc.PlanSku,
            AddOnSkus: doc.AddOnSkus,
            EnabledFeatureOverrides: doc.EnabledFeatureOverrides is null ? null : new HashSet<EntitlementFeature>(doc.EnabledFeatureOverrides),
            DisabledFeatureOverrides: doc.DisabledFeatureOverrides is null ? null : new HashSet<EntitlementFeature>(doc.DisabledFeatureOverrides),
            QuotaOverrides: quotaOverride,
            PilotExpiresAtUtc: doc.PilotExpiresAtUtc is { } pe ? new DateTimeOffset(DateTime.SpecifyKind(pe, DateTimeKind.Utc)) : null,
            PinnedCatalogVersion: doc.PinnedCatalogVersion,
            UpdatedAtUtc: doc.UpdatedAtUtc is { } ua ? new DateTimeOffset(DateTime.SpecifyKind(ua, DateTimeKind.Utc)) : null,
            UpdatedByActorId: doc.UpdatedByActorId);
    }

    public async Task UpsertAsync(TenantEntitlementAssignment assignment, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(assignment.TenantId);
        var doc = new AssignmentDoc
        {
            TenantId = norm,
            PlanSku = SlugNormalizer.Normalize(assignment.PlanSku),
            AddOnSkus = assignment.AddOnSkus.Select(SlugNormalizer.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            EnabledFeatureOverrides = assignment.EnabledFeatureOverrides?.ToList(),
            DisabledFeatureOverrides = assignment.DisabledFeatureOverrides?.ToList(),
            MaxSitesOverride = assignment.QuotaOverrides?.MaxSites,
            MaxActiveSubjectsOverride = assignment.QuotaOverrides?.MaxActiveSubjects,
            MaxMonthlyOcrDocsOverride = assignment.QuotaOverrides?.MaxMonthlyOcrDocs,
            MaxMonthlyWhatsAppConvsOverride = assignment.QuotaOverrides?.MaxMonthlyWhatsAppConvs,
            PilotExpiresAtUtc = assignment.PilotExpiresAtUtc?.UtcDateTime,
            PinnedCatalogVersion = assignment.PinnedCatalogVersion,
            UpdatedAtUtc = assignment.UpdatedAtUtc?.UtcDateTime ?? DateTime.UtcNow,
            UpdatedByActorId = assignment.UpdatedByActorId
        };
        await _collection.ReplaceOneAsync(d => d.TenantId == norm, doc, new ReplaceOptions { IsUpsert = true }, ct).ConfigureAwait(false);
    }
}

public sealed class MongoTenantUsageMeter(IMongoDatabase database) : ITenantUsageMeter
{
    private readonly IMongoCollection<UsageDoc> _collection = database.GetCollection<UsageDoc>("gp_usage_monthly");

    [BsonIgnoreExtraElements]
    private sealed class UsageDoc
    {
        [BsonId]
        public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string Period { get; set; } = string.Empty;
        public int WhatsAppConvs { get; set; }
        public int ManagedOcrDocs { get; set; }
    }

    public async Task<TenantMonthlyUsage> GetAsync(string tenantId, string period, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var id = $"{norm}:{period}";
        var doc = await _collection.Find(d => d.Id == id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc is null
            ? new TenantMonthlyUsage(norm, period, 0, 0)
            : new TenantMonthlyUsage(norm, period, doc.WhatsAppConvs, doc.ManagedOcrDocs);
    }

    public async Task<TenantMonthlyUsage> IncrementAsync(
        string tenantId,
        string period,
        int whatsAppConvsDelta = 0,
        int managedOcrDocsDelta = 0,
        CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var id = $"{norm}:{period}";
        var update = Builders<UsageDoc>.Update
            .SetOnInsert(d => d.TenantId, norm)
            .SetOnInsert(d => d.Period, period)
            .Inc(d => d.WhatsAppConvs, Math.Max(0, whatsAppConvsDelta))
            .Inc(d => d.ManagedOcrDocs, Math.Max(0, managedOcrDocsDelta));
        var doc = await _collection.FindOneAndUpdateAsync(
            Builders<UsageDoc>.Filter.Eq(d => d.Id, id),
            update,
            new FindOneAndUpdateOptions<UsageDoc> { IsUpsert = true, ReturnDocument = ReturnDocument.After },
            ct).ConfigureAwait(false);
        return new TenantMonthlyUsage(norm, period, doc.WhatsAppConvs, doc.ManagedOcrDocs);
    }
}
