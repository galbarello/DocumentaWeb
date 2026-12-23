using System.Globalization;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

public sealed record UpsertPackageRequest(
    PackageKind Kind,
    string DisplayName,
    decimal MonthlyPriceUsd,
    IReadOnlyList<EntitlementFeature> Features,
    QuotaLimits Quotas,
    int? DefaultPilotDays = null,
    bool IsActive = true);

public sealed record AssignTenantEntitlementsRequest(
    string PlanSku,
    IReadOnlyList<string>? AddOnSkus = null,
    IReadOnlyList<EntitlementFeature>? EnabledFeatureOverrides = null,
    IReadOnlyList<EntitlementFeature>? DisabledFeatureOverrides = null,
    QuotaLimits? QuotaOverrides = null,
    DateTimeOffset? PilotExpiresAtUtc = null,
    int? PinnedCatalogVersion = null);

internal static class EntitlementEndpoints
{
    public static void MapEntitlementEndpoints(this RouteGroupBuilder apiV1, AuthorizeAttribute auth)
    {
        MapPackageCatalogEndpoints(apiV1, auth);
        MapTenantEntitlementEndpoints(apiV1, auth);
    }

    private static void MapPackageCatalogEndpoints(RouteGroupBuilder apiV1, AuthorizeAttribute auth)
    {
        apiV1.MapGet("/admin/packages", (
            IPackageCatalogStore catalog,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var all = await catalog.GetAllAsync(ct).ConfigureAwait(false);
            return Results.Ok(all);
        })).RequireAuthorization(auth);

        apiV1.MapPut("/admin/packages/{sku}", (
            string sku,
            UpsertPackageRequest req,
            HttpContext http,
            IPackageCatalogStore catalog,
            IEntitlementEvaluator evaluator,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            if (!actor.IsPlatformAdmin)
            {
                throw DomainError.Named("forbidden-entitlement-admin", "Only PlatformAdmin may modify commercial package definitions.");
            }

            var normSku = SlugNormalizer.Normalize(sku);
            var existing = await catalog.GetBySkuAsync(normSku, ct).ConfigureAwait(false);
            var nextVersion = (existing?.CatalogVersion ?? 0) + 1;

            var pkg = new PackageDefinition(
                Sku: normSku,
                Kind: req.Kind,
                DisplayName: string.IsNullOrWhiteSpace(req.DisplayName) ? normSku : req.DisplayName.Trim(),
                MonthlyPriceUsd: Math.Max(0m, req.MonthlyPriceUsd),
                Features: new HashSet<EntitlementFeature>(req.Features ?? []),
                Quotas: req.Quotas,
                DefaultPilotDays: req.DefaultPilotDays,
                IsActive: req.IsActive,
                CatalogVersion: nextVersion,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedByActorId: actor.ActorId);

            await catalog.UpsertAsync(pkg, ct).ConfigureAwait(false);
            evaluator.InvalidateAll();
            return Results.Ok(pkg);
        })).RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapDelete("/admin/packages/{sku}", (
            string sku,
            HttpContext http,
            IPackageCatalogStore catalog,
            ITenantEntitlementStore store,
            IEntitlementEvaluator evaluator,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            if (!actor.IsPlatformAdmin)
            {
                throw DomainError.Named("forbidden-entitlement-admin", "Only PlatformAdmin may modify commercial package definitions.");
            }

            var normSku = SlugNormalizer.Normalize(sku);
            var assignments = await store.GetAllAsync(ct).ConfigureAwait(false);
            if (assignments.Any(a => string.Equals(a.PlanSku, normSku, StringComparison.OrdinalIgnoreCase)
                || a.AddOnSkus.Contains(normSku, StringComparer.OrdinalIgnoreCase)))
            {
                throw DomainError.Named("package-sku-in-use", $"Package SKU '{normSku}' is currently assigned to one or more tenants.");
            }

            var deleted = await catalog.DeleteAsync(normSku, ct).ConfigureAwait(false);
            if (!deleted)
            {
                return Results.NotFound();
            }

            evaluator.InvalidateAll();
            return Results.NoContent();
        })).RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapGet("/admin/entitlements", (
            HttpContext http,
            ITenantEntitlementStore store,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            if (!actor.IsPlatformAdmin)
            {
                throw DomainError.Named("forbidden-entitlement-admin", "Only PlatformAdmin may inspect all tenant entitlement assignments.");
            }

            return Results.Ok(await store.GetAllAsync(ct).ConfigureAwait(false));
        })).RequireAuthorization(auth);
    }

    private static void MapTenantEntitlementEndpoints(RouteGroupBuilder apiV1, AuthorizeAttribute auth)
    {

        apiV1.MapGet("/tenants/{tenantId}/entitlements", (
            string tenantId,
            HttpContext http,
            IEntitlementEvaluator evaluator,
            ITenantUsageMeter meter,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);

            var eff = await evaluator.ResolveAsync(tenantId, ct: ct).ConfigureAwait(false);
            var period = DateTimeOffset.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var usage = await meter.GetAsync(eff.TenantId, period, ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                eff.TenantId,
                eff.PlanSku,
                eff.PlanDisplayName,
                eff.AddOnSkus,
                Features = eff.Features.Select(f => f.ToString()).OrderBy(f => f, StringComparer.Ordinal).ToList(),
                eff.Quotas,
                eff.PilotExpiresAtUtc,
                eff.IsPilotExpired,
                eff.CatalogVersion,
                Usage = usage
            });
        })).RequireAuthorization(auth);

        apiV1.MapPut("/tenants/{tenantId}/entitlements", (
            string tenantId,
            AssignTenantEntitlementsRequest req,
            HttpContext http,
            IPackageCatalogStore catalog,
            ITenantEntitlementStore store,
            IEntitlementEvaluator evaluator,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            if (!actor.IsPlatformAdmin)
            {
                throw DomainError.Named("forbidden-entitlement-admin", "Only PlatformAdmin may assign or override tenant entitlements.");
            }

            var normTenant = SlugNormalizer.Normalize(tenantId);
            var normSku = SlugNormalizer.Normalize(req.PlanSku);
            var plan = await catalog.GetBySkuAsync(normSku, ct).ConfigureAwait(false)
                ?? throw DomainError.Named("unknown-package-sku", $"Unknown plan SKU '{req.PlanSku}'.");

            var pilotExpiry = req.PilotExpiresAtUtc
                ?? (plan.DefaultPilotDays is > 0 ? DateTimeOffset.UtcNow.AddDays(plan.DefaultPilotDays.Value) : (DateTimeOffset?)null);

            var assignment = new TenantEntitlementAssignment(
                TenantId: normTenant,
                PlanSku: normSku,
                AddOnSkus: (req.AddOnSkus ?? []).Select(SlugNormalizer.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                EnabledFeatureOverrides: req.EnabledFeatureOverrides is null ? null : new HashSet<EntitlementFeature>(req.EnabledFeatureOverrides),
                DisabledFeatureOverrides: req.DisabledFeatureOverrides is null ? null : new HashSet<EntitlementFeature>(req.DisabledFeatureOverrides),
                QuotaOverrides: req.QuotaOverrides,
                PilotExpiresAtUtc: pilotExpiry,
                PinnedCatalogVersion: req.PinnedCatalogVersion,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedByActorId: actor.ActorId);

            await store.UpsertAsync(assignment, ct).ConfigureAwait(false);
            evaluator.InvalidateTenant(normTenant);

            var resolved = await evaluator.ResolveAsync(normTenant, ct: ct).ConfigureAwait(false);
            return Results.Ok(resolved);
        })).RequireAuthorization(auth).DisableAntiforgery();
    }
}
