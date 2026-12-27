using System.Collections.Concurrent;
using System.Globalization;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Infrastructure.Observability;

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
    EnterpriseInfraAndEscrow = 10,
    ContractorAnalytics = 11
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
                EntitlementFeature.MultiCountryPacks,
                EntitlementFeature.ContractorAnalytics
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
