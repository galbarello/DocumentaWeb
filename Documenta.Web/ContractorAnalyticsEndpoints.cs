using System.Globalization;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

public static class ContractorAnalyticsEndpoints
{
    public static void MapContractorAnalyticsEndpoints(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var reports = apiV1.MapGroup("/tenants/{tenantId}/reports").RequireAuthorization(auth).DisableAntiforgery();

        reports.MapGet("/contractor-behavior", (
            string tenantId,
            int? days,
            string? siteId,
            HttpContext http,
            ContractorAnalyticsService analytics,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            EnsureHostReportReader(actor, tenantId);

            var windowDays = Math.Clamp(days ?? 30, 1, 365);
            var includeDetails = true;
            var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
            if (entitlements is not null)
            {
                var resolved = await entitlements.ResolveAsync(tenantId, ct: ct).ConfigureAwait(false);
                includeDetails = resolved.HasFeature(EntitlementFeature.ContractorAnalytics);
            }

            var scopeKey = $"r1:{windowDays}:{siteId ?? "*"}:{(includeDetails ? "full" : "sum")}";
            return await ProjectionETagHelper.ExecuteWithETagAsync(
                http,
                tenantId,
                scopeKey,
                () => analytics.BuildReportAsync(tenantId, windowDays, siteId, includeDetails, ct: ct),
                ct).ConfigureAwait(false);
        }));

        reports.MapGet("/contractor-behavior.csv", (
            string tenantId,
            int? days,
            string? siteId,
            HttpContext http,
            ContractorAnalyticsService analytics,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            EnsureHostReportReader(actor, tenantId);

            var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
            if (entitlements is not null)
            {
                await entitlements.EnsureFeatureAsync(tenantId, EntitlementFeature.ContractorAnalytics, ct: ct).ConfigureAwait(false);
            }

            var windowDays = Math.Clamp(days ?? 30, 1, 365);
            var report = await analytics.BuildReportAsync(tenantId, windowDays, siteId, includeDetails: true, ct: ct).ConfigureAwait(false);
            var csv = ContractorAnalyticsService.ToCsv(report);
            var normTenant = SlugNormalizer.Normalize(tenantId);
            http.Response.Headers.ContentDisposition = $"attachment; filename=\"contractor-behavior-{normTenant}-{windowDays}d.csv\"";
            return Results.Text(csv, "text/csv; charset=utf-8");
        }));

        reports.MapPost("/pivot", (
            string tenantId,
            PivotQueryRequest request,
            HttpContext http,
            IReportSandboxService sandbox,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var scope = ResolveReportScope(actor, tenantId);

            var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
            if (entitlements is not null)
            {
                await entitlements.EnsureFeatureAsync(tenantId, EntitlementFeature.ContractorAnalytics, ct: ct).ConfigureAwait(false);
            }

            var result = await sandbox.ExecutePivotAsync(tenantId, scope, request, ct: ct).ConfigureAwait(false);
            return Results.Ok(result);
        }));

        reports.MapPost("/pivot.csv", (
            string tenantId,
            PivotQueryRequest request,
            HttpContext http,
            IReportSandboxService sandbox,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var scope = ResolveReportScope(actor, tenantId);

            var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
            if (entitlements is not null)
            {
                await entitlements.EnsureFeatureAsync(tenantId, EntitlementFeature.ContractorAnalytics, ct: ct).ConfigureAwait(false);
            }

            var result = await sandbox.ExecutePivotAsync(tenantId, scope, request, ct: ct).ConfigureAwait(false);
            var csv = ReportSandboxService.ToCsv(result);
            var normTenant = SlugNormalizer.Normalize(tenantId);
            http.Response.Headers.ContentDisposition = $"attachment; filename=\"pivot-{normTenant}-{result.Dataset.ToString().ToLowerInvariant()}.csv\"";
            return Results.Text(csv, "text/csv; charset=utf-8");
        }));
    }

    internal static ReportActorScope ResolveReportScope(TenantActorContext actor, string tenantId)
    {
        if (GatePassEndpoints.IsHostWideReader(actor, tenantId))
        {
            return ReportActorScope.HostWide();
        }
        if (actor.HasRole(GatePassRole.ContractorAdmin) || actor.HasRole(GatePassRole.ContractorWorker))
        {
            return ReportActorScope.Contractor(actor.ContractorOrgId ?? string.Empty);
        }
        throw DomainError.Named("forbidden-reports", "Insufficient permissions to access tenant reports.");
    }

    private static void EnsureHostReportReader(TenantActorContext actor, string tenantId)
    {
        if (!GatePassEndpoints.IsHostWideReader(actor, tenantId))
        {
            throw DomainError.Named("forbidden-host-reports", "Only HostAdmin, Reviewer, Auditor, or PlatformAdmin may access host contractor reports.");
        }
    }
}
