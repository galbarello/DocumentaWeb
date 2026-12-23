using System.Globalization;
using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Web.Components.Pages;

public partial class AdminPlans
{
    private const string TabCatalog = "catalog";
    private const string TabTenants = "tenants";

    private sealed record TenantSubscriptionRow(TenantEntitlementAssignment Assignment, TenantMonthlyUsage Usage);

    private string _activeTab = TabCatalog;
    private bool _isBusy;
    private string? _errorMessage;
    private string? _statusMessage;

    private List<PackageDefinition> _packages = [];
    private List<TenantSubscriptionRow> _assignments = [];
    private int _activePlansCount;
    private int _activeAddOnsCount;
    private int _expiringPilotsCount;
    private decimal _estimatedMrrUsd;

    private bool _isEditingExisting;
    private string _editSku = string.Empty;
    private PackageKind _editKind = PackageKind.Plan;
    private string _editDisplayName = string.Empty;
    private decimal _editPriceUsd;
    private int _editMaxSites = 1;
    private int _editMaxSubjects = 150;
    private int _editMaxOcrDocs;
    private int _editMaxWhatsAppConvs;
    private int? _editPilotDays;
    private bool _editIsActive = true;
    private HashSet<EntitlementFeature> _editFeatures = [EntitlementFeature.CoreGatePassQr, EntitlementFeature.TierZeroStatutoryOcr];

    private string _assignTenantId = string.Empty;
    private string _assignPlanSku = DefaultPackageCatalog.GrowthSku;
    private string _assignPilotExpiresIso = string.Empty;
    private HashSet<string> _assignAddOnSkus = new(StringComparer.OrdinalIgnoreCase);

    private bool IsPlatformAdmin => ActorService.IsAuthenticated && ActorService.TenantActor.IsPlatformAdmin;

    protected override async Task OnInitializedAsync()
    {
        await ActorService.RefreshAsync();
        if (IsPlatformAdmin)
        {
            await RefreshAsync();
        }
    }

    private async Task RefreshAsync()
    {
        _isBusy = true;
        _errorMessage = null;
        try
        {
            _packages = (await CatalogStore.GetAllAsync()).ToList();
            var rawAssignments = await EntitlementStore.GetAllAsync();
            var period = DateTimeOffset.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);

            var rows = new List<TenantSubscriptionRow>(rawAssignments.Count);
            foreach (var a in rawAssignments)
            {
                var usage = await UsageMeter.GetAsync(a.TenantId, period);
                rows.Add(new TenantSubscriptionRow(a, usage));
            }

            _assignments = rows;
            ComputeKpis();
        }
        catch (Exception ex)
        {
            _errorMessage = ex.Message;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void ComputeKpis()
    {
        var bySku = _packages.ToDictionary(p => p.Sku, StringComparer.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow;

        _activePlansCount = _packages.Count(p => p.Kind == PackageKind.Plan && p.IsActive);
        _activeAddOnsCount = _packages.Count(p => p.Kind == PackageKind.AddOn && p.IsActive);
        _expiringPilotsCount = _assignments.Count(r =>
            r.Assignment.PilotExpiresAtUtc is { } exp && exp > now && exp <= now.AddDays(7));

        decimal mrr = 0m;
        foreach (var row in _assignments)
        {
            if (row.Assignment.PilotExpiresAtUtc is { } exp && exp <= now)
            {
                continue;
            }

            if (bySku.TryGetValue(row.Assignment.PlanSku, out var plan))
            {
                mrr += plan.MonthlyPriceUsd;
            }

            foreach (var addOnSku in row.Assignment.AddOnSkus)
            {
                if (bySku.TryGetValue(addOnSku, out var addOn))
                {
                    mrr += addOn.MonthlyPriceUsd;
                }
            }
        }

        _estimatedMrrUsd = mrr;
    }

    private void StartNewOffering()
    {
        _isEditingExisting = false;
        _editSku = string.Empty;
        _editKind = PackageKind.Plan;
        _editDisplayName = string.Empty;
        _editPriceUsd = 0m;
        _editMaxSites = 1;
        _editMaxSubjects = 150;
        _editMaxOcrDocs = 0;
        _editMaxWhatsAppConvs = 0;
        _editPilotDays = null;
        _editIsActive = true;
        _editFeatures = [EntitlementFeature.CoreGatePassQr, EntitlementFeature.TierZeroStatutoryOcr];
    }

    private void LoadForEdit(PackageDefinition pkg)
    {
        _isEditingExisting = true;
        _editSku = pkg.Sku;
        _editKind = pkg.Kind;
        _editDisplayName = pkg.DisplayName;
        _editPriceUsd = pkg.MonthlyPriceUsd;
        _editMaxSites = pkg.Quotas.MaxSites;
        _editMaxSubjects = pkg.Quotas.MaxActiveSubjects;
        _editMaxOcrDocs = pkg.Quotas.MaxMonthlyOcrDocs;
        _editMaxWhatsAppConvs = pkg.Quotas.MaxMonthlyWhatsAppConvs;
        _editPilotDays = pkg.DefaultPilotDays;
        _editIsActive = pkg.IsActive;
        _editFeatures = new HashSet<EntitlementFeature>(pkg.Features);
    }

    private void ToggleEditFeature(EntitlementFeature feature, bool enabled)
    {
        if (enabled)
        {
            _editFeatures.Add(feature);
        }
        else
        {
            _editFeatures.Remove(feature);
        }
    }

    private async Task SaveOfferingAsync()
    {
        _errorMessage = null;
        _statusMessage = null;
        if (string.IsNullOrWhiteSpace(_editSku))
        {
            _errorMessage = L.T("adminPlans.skuRequired");
            return;
        }

        _isBusy = true;
        try
        {
            var normSku = SlugNormalizer.Normalize(_editSku);
            var existing = await CatalogStore.GetBySkuAsync(normSku);
            var pkg = new PackageDefinition(
                Sku: normSku,
                Kind: _editKind,
                DisplayName: string.IsNullOrWhiteSpace(_editDisplayName) ? normSku : _editDisplayName.Trim(),
                MonthlyPriceUsd: Math.Max(0m, _editPriceUsd),
                Features: new HashSet<EntitlementFeature>(_editFeatures),
                Quotas: new QuotaLimits(_editMaxSites, _editMaxSubjects, _editMaxOcrDocs, _editMaxWhatsAppConvs),
                DefaultPilotDays: _editPilotDays is > 0 ? _editPilotDays : null,
                IsActive: _editIsActive,
                CatalogVersion: (existing?.CatalogVersion ?? 0) + 1,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedByActorId: ActorService.TenantActor.ActorId);

            await CatalogStore.UpsertAsync(pkg);
            EntitlementEvaluator.InvalidateAll();
            _statusMessage = L.T("adminPlans.offeringSaved");
            StartNewOffering();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = ex.Message;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task DeleteOfferingAsync(string sku)
    {
        _errorMessage = null;
        _statusMessage = null;
        _isBusy = true;
        try
        {
            var normSku = SlugNormalizer.Normalize(sku);
            var currentAssignments = await EntitlementStore.GetAllAsync();
            if (currentAssignments.Any(a => string.Equals(a.PlanSku, normSku, StringComparison.OrdinalIgnoreCase)
                || a.AddOnSkus.Contains(normSku, StringComparer.OrdinalIgnoreCase)))
            {
                throw DomainError.Named("package-sku-in-use", $"Package SKU '{normSku}' is currently assigned to one or more tenants.");
            }

            await CatalogStore.DeleteAsync(normSku);
            EntitlementEvaluator.InvalidateAll();
            _statusMessage = L.T("adminPlans.offeringDeleted");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = ex.Message;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void LoadTenantForEdit(TenantEntitlementAssignment assignment)
    {
        _assignTenantId = assignment.TenantId;
        _assignPlanSku = assignment.PlanSku;
        _assignAddOnSkus = new HashSet<string>(assignment.AddOnSkus, StringComparer.OrdinalIgnoreCase);
        _assignPilotExpiresIso = assignment.PilotExpiresAtUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private void ToggleAssignAddOn(string sku, bool enabled)
    {
        if (enabled)
        {
            _assignAddOnSkus.Add(sku);
        }
        else
        {
            _assignAddOnSkus.Remove(sku);
        }
    }

    private async Task SaveTenantAssignmentAsync()
    {
        _errorMessage = null;
        _statusMessage = null;
        if (string.IsNullOrWhiteSpace(_assignTenantId))
        {
            _errorMessage = L.T("adminPlans.tenantRequired");
            return;
        }

        _isBusy = true;
        try
        {
            var normTenant = SlugNormalizer.Normalize(_assignTenantId);
            DateTimeOffset? pilotExpires = null;
            if (!string.IsNullOrWhiteSpace(_assignPilotExpiresIso)
                && DateTimeOffset.TryParse(_assignPilotExpiresIso.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            {
                pilotExpires = parsed.ToUniversalTime();
            }

            var assignment = new TenantEntitlementAssignment(
                TenantId: normTenant,
                PlanSku: SlugNormalizer.Normalize(_assignPlanSku),
                AddOnSkus: _assignAddOnSkus.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                PilotExpiresAtUtc: pilotExpires,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedByActorId: ActorService.TenantActor.ActorId);

            await EntitlementStore.UpsertAsync(assignment);
            EntitlementEvaluator.InvalidateTenant(normTenant);
            _statusMessage = L.T("adminPlans.assignmentSaved");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorMessage = ex.Message;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private static string FormatQuotas(QuotaLimits q) =>
        $"{FormatLimit(q.MaxSites)} / {FormatLimit(q.MaxActiveSubjects)} / {FormatLimit(q.MaxMonthlyOcrDocs)} / {FormatLimit(q.MaxMonthlyWhatsAppConvs)}";

    private static string FormatLimit(int value) => value < 0 ? "∞" : value.ToString(CultureInfo.InvariantCulture);
}
