using System.Collections.Concurrent;
using System.Globalization;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Infrastructure.Observability;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Domain.GatePass;

public enum EntitlementFeature
{
    CoreGatePassQr = 0,
    TierZeroStatutoryOcr = 1,
    ByoaiCustomKey = 2,
    ManagedOcr = 3,
    WhatsAppIntakeAndWaiver = 4,
    SensitivePiiLinkOnly = 5,
    MonthlyComplianceAndErpClearance = 6,
    WebhooksAndLegalAuditPack = 7,
    MultiCountryPacks = 8,
    SsoOidc = 9,
    EnterpriseInfraAndEscrow = 10
}

public enum PackageKind
{
    Plan = 0,
    AddOn = 1
}

/// <summary>Numeric quota bounds for a package or resolved tenant entitlement (<c>-1</c> means unlimited).</summary>
public sealed record QuotaLimits(
    int MaxSites,
    int MaxActiveSubjects,
    int MaxMonthlyOcrDocs,
    int MaxMonthlyWhatsAppConvs)
{
    public static int MergeLimit(int a, int b)
    {
        if (a < 0 || b < 0)
        {
            return -1;
        }

        return Math.Max(a, b);
    }

    public static int AddLimit(int baseVal, int addVal)
    {
        if (baseVal < 0 || addVal < 0)
        {
            return -1;
        }

        return baseVal + addVal;
    }
}

/// <summary>
/// Dynamic package definition (either a base plan SKU or an attachable add-on SKU) stored in <c>gp_package_catalog</c>.
/// Can be updated at runtime by <c>PlatformAdmin</c> to respond to market movements without redeploying code.
/// </summary>
public sealed record PackageDefinition(
    string Sku,
    PackageKind Kind,
    string DisplayName,
    decimal MonthlyPriceUsd,
    IReadOnlySet<EntitlementFeature> Features,
    QuotaLimits Quotas,
    int? DefaultPilotDays = null,
    bool IsActive = true,
    int CatalogVersion = 1,
    DateTimeOffset? UpdatedAtUtc = null,
    string UpdatedByActorId = "system");

/// <summary>Per-tenant commercial assignment resolving base plan + add-ons + time-bounded promos + overrides.</summary>
public sealed record TenantEntitlementAssignment(
    string TenantId,
    string PlanSku,
    IReadOnlyList<string> AddOnSkus,
    IReadOnlySet<EntitlementFeature>? EnabledFeatureOverrides = null,
    IReadOnlySet<EntitlementFeature>? DisabledFeatureOverrides = null,
    QuotaLimits? QuotaOverrides = null,
    DateTimeOffset? PilotExpiresAtUtc = null,
    int? PinnedCatalogVersion = null,
    DateTimeOffset? UpdatedAtUtc = null,
    string UpdatedByActorId = "system");

public sealed record TenantMonthlyUsage(
    string TenantId,
    string Period,
    int WhatsAppConvs,
    int ManagedOcrDocs);

public sealed record EffectiveTenantEntitlements(
    string TenantId,
    string PlanSku,
    string PlanDisplayName,
    IReadOnlyList<string> AddOnSkus,
    IReadOnlySet<EntitlementFeature> Features,
    QuotaLimits Quotas,
    DateTimeOffset? PilotExpiresAtUtc,
    bool IsPilotExpired,
    int CatalogVersion)
{
    public bool HasFeature(EntitlementFeature feature) => Features.Contains(feature);
}

public static class DefaultPackageCatalog
{
    public const string ShadowPilotSku = "shadow-pilot";
    public const string StarterSku = "starter";
    public const string GrowthSku = "growth";
    public const string EnterpriseSku = "enterprise";

    public const string AddOnManagedOcr500Sku = "addon-managed-ocr-500";
    public const string AddOnWhatsApp500Sku = "addon-whatsapp-500";
    public const string AddOnErpClearanceSku = "addon-erp-clearance";
    public const string AddOnPiiLinkOnlySku = "addon-pii-link-only";

    public static IReadOnlyList<PackageDefinition> All { get; } =
    [
        new(
            Sku: ShadowPilotSku,
            Kind: PackageKind.Plan,
            DisplayName: "30-Day Shadow-Mode Pilot",
            MonthlyPriceUsd: 0m,
            Features: new HashSet<EntitlementFeature>
            {
                EntitlementFeature.CoreGatePassQr,
                EntitlementFeature.TierZeroStatutoryOcr,
                EntitlementFeature.ManagedOcr,
                EntitlementFeature.WhatsAppIntakeAndWaiver,
                EntitlementFeature.SensitivePiiLinkOnly,
                EntitlementFeature.MonthlyComplianceAndErpClearance,
                EntitlementFeature.WebhooksAndLegalAuditPack
            },
            Quotas: new QuotaLimits(MaxSites: 1, MaxActiveSubjects: 25, MaxMonthlyOcrDocs: 100, MaxMonthlyWhatsAppConvs: 200),
            DefaultPilotDays: 30),
        new(
            Sku: StarterSku,
            Kind: PackageKind.Plan,
            DisplayName: "Starter",
            MonthlyPriceUsd: 199m,
            Features: new HashSet<EntitlementFeature>
            {
                EntitlementFeature.CoreGatePassQr,
                EntitlementFeature.TierZeroStatutoryOcr,
                EntitlementFeature.ByoaiCustomKey
            },
            Quotas: new QuotaLimits(MaxSites: 1, MaxActiveSubjects: 150, MaxMonthlyOcrDocs: 0, MaxMonthlyWhatsAppConvs: 0)),
        new(
            Sku: GrowthSku,
            Kind: PackageKind.Plan,
            DisplayName: "Growth",
            MonthlyPriceUsd: 499m,
            Features: new HashSet<EntitlementFeature>
            {
                EntitlementFeature.CoreGatePassQr,
                EntitlementFeature.TierZeroStatutoryOcr,
                EntitlementFeature.ByoaiCustomKey,
                EntitlementFeature.ManagedOcr,
                EntitlementFeature.WhatsAppIntakeAndWaiver,
                EntitlementFeature.SensitivePiiLinkOnly,
                EntitlementFeature.MonthlyComplianceAndErpClearance,
                EntitlementFeature.WebhooksAndLegalAuditPack,
                EntitlementFeature.MultiCountryPacks
            },
            Quotas: new QuotaLimits(MaxSites: 5, MaxActiveSubjects: 750, MaxMonthlyOcrDocs: 2500, MaxMonthlyWhatsAppConvs: 1500)),
        new(
            Sku: EnterpriseSku,
            Kind: PackageKind.Plan,
            DisplayName: "Enterprise / Self-Hosted",
            MonthlyPriceUsd: 1500m,
            Features: new HashSet<EntitlementFeature>(Enum.GetValues<EntitlementFeature>()),
            Quotas: new QuotaLimits(MaxSites: -1, MaxActiveSubjects: -1, MaxMonthlyOcrDocs: -1, MaxMonthlyWhatsAppConvs: 5000)),
        new(
            Sku: AddOnManagedOcr500Sku,
            Kind: PackageKind.AddOn,
            DisplayName: "Managed Gemini Flash OCR (+500 docs/mo)",
            MonthlyPriceUsd: 99m,
            Features: new HashSet<EntitlementFeature> { EntitlementFeature.ManagedOcr },
            Quotas: new QuotaLimits(MaxSites: 0, MaxActiveSubjects: 0, MaxMonthlyOcrDocs: 500, MaxMonthlyWhatsAppConvs: 0)),
        new(
            Sku: AddOnWhatsApp500Sku,
            Kind: PackageKind.AddOn,
            DisplayName: "WhatsApp Intake + 72h Waiver (+500 convs/mo)",
            MonthlyPriceUsd: 49m,
            Features: new HashSet<EntitlementFeature> { EntitlementFeature.WhatsAppIntakeAndWaiver },
            Quotas: new QuotaLimits(MaxSites: 0, MaxActiveSubjects: 0, MaxMonthlyOcrDocs: 0, MaxMonthlyWhatsAppConvs: 500)),
        new(
            Sku: AddOnErpClearanceSku,
            Kind: PackageKind.AddOn,
            DisplayName: "ERP Payment Clearance & Legal Audit Pack",
            MonthlyPriceUsd: 79m,
            Features: new HashSet<EntitlementFeature>
            {
                EntitlementFeature.MonthlyComplianceAndErpClearance,
                EntitlementFeature.WebhooksAndLegalAuditPack
            },
            Quotas: new QuotaLimits(0, 0, 0, 0)),
        new(
            Sku: AddOnPiiLinkOnlySku,
            Kind: PackageKind.AddOn,
            DisplayName: "Sensitive PII Link-Only Compliance Mode",
            MonthlyPriceUsd: 49m,
            Features: new HashSet<EntitlementFeature> { EntitlementFeature.SensitivePiiLinkOnly },
            Quotas: new QuotaLimits(0, 0, 0, 0))
    ];
}

public interface IPackageCatalogStore
{
    Task<IReadOnlyList<PackageDefinition>> GetAllAsync(CancellationToken ct = default);
    Task<PackageDefinition?> GetBySkuAsync(string sku, CancellationToken ct = default);
    Task UpsertAsync(PackageDefinition package, CancellationToken ct = default);
    Task<bool> DeleteAsync(string sku, CancellationToken ct = default);
}

public interface ITenantEntitlementStore
{
    Task<IReadOnlyList<TenantEntitlementAssignment>> GetAllAsync(CancellationToken ct = default);
    Task<TenantEntitlementAssignment?> GetAsync(string tenantId, CancellationToken ct = default);
    Task UpsertAsync(TenantEntitlementAssignment assignment, CancellationToken ct = default);
}

public interface ITenantUsageMeter
{
    Task<TenantMonthlyUsage> GetAsync(string tenantId, string period, CancellationToken ct = default);
    Task<TenantMonthlyUsage> IncrementAsync(string tenantId, string period, int whatsAppConvsDelta = 0, int managedOcrDocsDelta = 0, CancellationToken ct = default);
}

public sealed class InMemoryPackageCatalogStore : IPackageCatalogStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, PackageDefinition> _packages =
        DefaultPackageCatalog.All.ToDictionary(p => p.Sku, StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<PackageDefinition>> GetAllAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<PackageDefinition>>(_packages.Values.OrderBy(p => p.Kind).ThenBy(p => p.MonthlyPriceUsd).ToList());
        }
    }

    public Task<PackageDefinition?> GetBySkuAsync(string sku, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(sku);
        lock (_lock)
        {
            return Task.FromResult(_packages.TryGetValue(norm, out var p) ? p : null);
        }
    }

    public Task UpsertAsync(PackageDefinition package, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var norm = SlugNormalizer.Normalize(package.Sku);
        lock (_lock)
        {
            _packages[norm] = package with { Sku = norm };
        }

        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string sku, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(sku);
        lock (_lock)
        {
            return Task.FromResult(_packages.Remove(norm));
        }
    }
}

public sealed class InMemoryTenantEntitlementStore : ITenantEntitlementStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, TenantEntitlementAssignment> _assignments = new(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<TenantEntitlementAssignment>> GetAllAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<TenantEntitlementAssignment>>(
                _assignments.Values.OrderBy(a => a.TenantId, StringComparer.OrdinalIgnoreCase).ToList());
        }
    }

    public Task<TenantEntitlementAssignment?> GetAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            return Task.FromResult(_assignments.TryGetValue(norm, out var a) ? a : null);
        }
    }

    public Task UpsertAsync(TenantEntitlementAssignment assignment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        var norm = SlugNormalizer.Normalize(assignment.TenantId);
        lock (_lock)
        {
            _assignments[norm] = assignment with { TenantId = norm };
        }

        return Task.CompletedTask;
    }
}

public sealed class InMemoryTenantUsageMeter : ITenantUsageMeter
{
    private readonly ConcurrentDictionary<string, TenantMonthlyUsage> _usage = new(StringComparer.OrdinalIgnoreCase);

    public Task<TenantMonthlyUsage> GetAsync(string tenantId, string period, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var key = $"{norm}:{period}";
        return Task.FromResult(_usage.TryGetValue(key, out var u) ? u : new TenantMonthlyUsage(norm, period, 0, 0));
    }

    public Task<TenantMonthlyUsage> IncrementAsync(
        string tenantId,
        string period,
        int whatsAppConvsDelta = 0,
        int managedOcrDocsDelta = 0,
        CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var key = $"{norm}:{period}";
        var updated = _usage.AddOrUpdate(
            key,
            _ => new TenantMonthlyUsage(norm, period, Math.Max(0, whatsAppConvsDelta), Math.Max(0, managedOcrDocsDelta)),
            (_, existing) => existing with
            {
                WhatsAppConvs = existing.WhatsAppConvs + Math.Max(0, whatsAppConvsDelta),
                ManagedOcrDocs = existing.ManagedOcrDocs + Math.Max(0, managedOcrDocsDelta)
            });
        return Task.FromResult(updated);
    }
}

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

        var count = await _collection.CountDocumentsAsync(Builders<PackageDoc>.Filter.Empty, cancellationToken: ct).ConfigureAwait(false);
        if (count == 0)
        {
            foreach (var pkg in DefaultPackageCatalog.All)
            {
                await _collection.ReplaceOneAsync(
                    d => d.Sku == pkg.Sku,
                    ToDoc(pkg),
                    new ReplaceOptions { IsUpsert = true },
                    ct).ConfigureAwait(false);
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

public interface IEntitlementEvaluator
{
    Task<EffectiveTenantEntitlements> ResolveAsync(string tenantId, DateTimeOffset? nowUtc = null, CancellationToken ct = default);
    Task EnsureFeatureAsync(string tenantId, EntitlementFeature feature, DateTimeOffset? nowUtc = null, CancellationToken ct = default);
    Task EnsureSubjectAndSiteQuotaAsync(string tenantId, int currentActiveSubjects, IReadOnlyList<string>? requestedSiteIds = null, int existingSiteCount = 0, DateTimeOffset? nowUtc = null, CancellationToken ct = default);
    Task<bool> TryConsumeWhatsAppConvAsync(string tenantId, DateTimeOffset? nowUtc = null, CancellationToken ct = default);
    Task<bool> TryConsumeManagedOcrDocAsync(string tenantId, DateTimeOffset? nowUtc = null, CancellationToken ct = default);
    void InvalidateTenant(string tenantId);
    void InvalidateAll();
}

public sealed class EntitlementEvaluator(
    IPackageCatalogStore catalogStore,
    ITenantEntitlementStore assignmentStore,
    ITenantUsageMeter usageMeter,
    string defaultPlanSku = DefaultPackageCatalog.GrowthSku) : IEntitlementEvaluator
{
    private readonly ConcurrentDictionary<string, (EffectiveTenantEntitlements Value, DateTimeOffset CachedAt)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    public async Task<EffectiveTenantEntitlements> ResolveAsync(
        string tenantId,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        if (nowUtc is null
            && _cache.TryGetValue(norm, out var cached)
            && now - cached.CachedAt < CacheTtl)
        {
            return cached.Value;
        }

        var assignment = await assignmentStore.GetAsync(norm, ct).ConfigureAwait(false);
        var planSku = string.IsNullOrWhiteSpace(assignment?.PlanSku) ? defaultPlanSku : assignment.PlanSku;
        var basePlan = await catalogStore.GetBySkuAsync(planSku, ct).ConfigureAwait(false)
            ?? DefaultPackageCatalog.All.First(p => p.Sku == DefaultPackageCatalog.StarterSku);

        var features = new HashSet<EntitlementFeature>(basePlan.Features);
        var quotas = basePlan.Quotas;
        var addOnSkus = assignment?.AddOnSkus ?? [];
        var maxVersion = basePlan.CatalogVersion;

        foreach (var addOnSku in addOnSkus)
        {
            var addOn = await catalogStore.GetBySkuAsync(addOnSku, ct).ConfigureAwait(false);
            if (addOn is null || !addOn.IsActive)
            {
                continue;
            }

            foreach (var f in addOn.Features)
            {
                features.Add(f);
            }

            quotas = new QuotaLimits(
                QuotaLimits.AddLimit(quotas.MaxSites, addOn.Quotas.MaxSites),
                QuotaLimits.AddLimit(quotas.MaxActiveSubjects, addOn.Quotas.MaxActiveSubjects),
                QuotaLimits.AddLimit(quotas.MaxMonthlyOcrDocs, addOn.Quotas.MaxMonthlyOcrDocs),
                QuotaLimits.AddLimit(quotas.MaxMonthlyWhatsAppConvs, addOn.Quotas.MaxMonthlyWhatsAppConvs));
            maxVersion = Math.Max(maxVersion, addOn.CatalogVersion);
        }

        if (assignment?.EnabledFeatureOverrides is { Count: > 0 } enabled)
        {
            foreach (var f in enabled)
            {
                features.Add(f);
            }
        }

        if (assignment?.DisabledFeatureOverrides is { Count: > 0 } disabled)
        {
            foreach (var f in disabled)
            {
                features.Remove(f);
            }
        }

        if (assignment?.QuotaOverrides is { } qOverride)
        {
            quotas = qOverride;
        }

        var pilotExpires = assignment?.PilotExpiresAtUtc;
        var isExpired = pilotExpires is not null && now >= pilotExpires.Value;

        var resolved = new EffectiveTenantEntitlements(
            TenantId: norm,
            PlanSku: basePlan.Sku,
            PlanDisplayName: basePlan.DisplayName,
            AddOnSkus: addOnSkus,
            Features: features,
            Quotas: quotas,
            PilotExpiresAtUtc: pilotExpires,
            IsPilotExpired: isExpired,
            CatalogVersion: assignment?.PinnedCatalogVersion ?? maxVersion);

        if (nowUtc is null)
        {
            _cache[norm] = (resolved, now);
        }

        return resolved;
    }

    public async Task EnsureFeatureAsync(
        string tenantId,
        EntitlementFeature feature,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var eff = await ResolveAsync(tenantId, nowUtc, ct).ConfigureAwait(false);
        if (eff.IsPilotExpired)
        {
            DocumentaTelemetry.EntitlementDenials.Add(1, new KeyValuePair<string, object?>("kind", "pilot-expired"));
            throw DomainError.Named(
                "entitlement-pilot-expired",
                $"The 30-day Shadow-Mode Pilot for tenant '{eff.TenantId}' expired on {eff.PilotExpiresAtUtc:yyyy-MM-dd}. Upgrade to Starter or Growth to continue.");
        }

        if (!eff.HasFeature(feature))
        {
            DocumentaTelemetry.EntitlementDenials.Add(1,
                new KeyValuePair<string, object?>("kind", "feature"),
                new KeyValuePair<string, object?>("feature", feature.ToString()));
            throw DomainError.Named(
                "entitlement-feature-disabled",
                $"Feature '{feature}' is not enabled on plan '{eff.PlanDisplayName}'. Upgrade your plan or attach the corresponding add-on.");
        }
    }

    public async Task EnsureSubjectAndSiteQuotaAsync(
        string tenantId,
        int currentActiveSubjects,
        IReadOnlyList<string>? requestedSiteIds = null,
        int existingSiteCount = 0,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var eff = await ResolveAsync(tenantId, nowUtc, ct).ConfigureAwait(false);
        if (eff.IsPilotExpired)
        {
            DocumentaTelemetry.EntitlementDenials.Add(1, new KeyValuePair<string, object?>("kind", "pilot-expired"));
            throw DomainError.Named(
                "entitlement-pilot-expired",
                $"The 30-day Shadow-Mode Pilot for tenant '{eff.TenantId}' expired on {eff.PilotExpiresAtUtc:yyyy-MM-dd}. Upgrade to Starter or Growth to continue.");
        }

        if (eff.Quotas.MaxActiveSubjects >= 0 && currentActiveSubjects >= eff.Quotas.MaxActiveSubjects)
        {
            DocumentaTelemetry.EntitlementDenials.Add(1,
                new KeyValuePair<string, object?>("kind", "quota"),
                new KeyValuePair<string, object?>("quota", "subjects"));
            throw DomainError.Named(
                "entitlement-quota-exceeded",
                $"Active subject limit ({eff.Quotas.MaxActiveSubjects}) reached for plan '{eff.PlanDisplayName}'.");
        }

        if (eff.Quotas.MaxSites >= 0 && requestedSiteIds is { Count: > 0 })
        {
            var distinct = requestedSiteIds.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (Math.Max(distinct, existingSiteCount) > eff.Quotas.MaxSites)
            {
                DocumentaTelemetry.EntitlementDenials.Add(1,
                    new KeyValuePair<string, object?>("kind", "quota"),
                    new KeyValuePair<string, object?>("quota", "sites"));
                throw DomainError.Named(
                    "entitlement-quota-exceeded",
                    $"Site limit ({eff.Quotas.MaxSites}) exceeded for plan '{eff.PlanDisplayName}'.");
            }
        }
    }

    public async Task<bool> TryConsumeWhatsAppConvAsync(
        string tenantId,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var eff = await ResolveAsync(tenantId, now, ct).ConfigureAwait(false);
        if (eff.IsPilotExpired || !eff.HasFeature(EntitlementFeature.WhatsAppIntakeAndWaiver))
        {
            DocumentaTelemetry.EntitlementDenials.Add(1, new KeyValuePair<string, object?>("kind", "whatsapp-disabled"));
            return false;
        }

        var period = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (eff.Quotas.MaxMonthlyWhatsAppConvs >= 0)
        {
            var usage = await usageMeter.GetAsync(eff.TenantId, period, ct).ConfigureAwait(false);
            if (usage.WhatsAppConvs >= eff.Quotas.MaxMonthlyWhatsAppConvs)
            {
                DocumentaTelemetry.EntitlementDenials.Add(1,
                    new KeyValuePair<string, object?>("kind", "quota"),
                    new KeyValuePair<string, object?>("quota", "whatsapp-convs"));
                return false;
            }
        }

        await usageMeter.IncrementAsync(eff.TenantId, period, whatsAppConvsDelta: 1, ct: ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> TryConsumeManagedOcrDocAsync(
        string tenantId,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var eff = await ResolveAsync(tenantId, now, ct).ConfigureAwait(false);
        if (eff.IsPilotExpired || !eff.HasFeature(EntitlementFeature.ManagedOcr))
        {
            return false;
        }

        var period = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (eff.Quotas.MaxMonthlyOcrDocs >= 0)
        {
            var usage = await usageMeter.GetAsync(eff.TenantId, period, ct).ConfigureAwait(false);
            if (usage.ManagedOcrDocs >= eff.Quotas.MaxMonthlyOcrDocs)
            {
                DocumentaTelemetry.EntitlementDenials.Add(1,
                    new KeyValuePair<string, object?>("kind", "quota"),
                    new KeyValuePair<string, object?>("quota", "managed-ocr"));
                return false;
            }
        }

        await usageMeter.IncrementAsync(eff.TenantId, period, managedOcrDocsDelta: 1, ct: ct).ConfigureAwait(false);
        return true;
    }

    public void InvalidateTenant(string tenantId) =>
        _cache.TryRemove(SlugNormalizer.Normalize(tenantId), out _);

    public void InvalidateAll() => _cache.Clear();
}
