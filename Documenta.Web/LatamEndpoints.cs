using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Localization;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

internal static class LatamEndpoints
{
    internal sealed record ValidateTaxIdRequest(string CountryCode, string Value);

    public static void MapLatamApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };

        apiV1.MapGet("/latam/country-packs", () => Results.Ok(LatamCountryPackCatalog.GetAll()))
            .RequireAuthorization(auth);

        apiV1.MapPost("/latam/validate-tax-id", (ValidateTaxIdRequest req) =>
        {
            var result = LatamTaxIdValidator.Validate(req.CountryCode, req.Value);
            return Results.Ok(result);
        }).RequireAuthorization(auth).DisableAntiforgery();

        var tenants = apiV1.MapGroup("/tenants/{tenantId}").RequireAuthorization(auth);

        tenants.MapPost("/country-packs/{countryCode}/provision", (
            string tenantId,
            string countryCode,
            HttpContext http,
            LatamCountryPackProvisioner provisioner,
            IGatePassReadStore readStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
            if (entitlements is not null)
            {
                var existing = await readStore.GetProfilesAsync(tenantId, ct).ConfigureAwait(false);
                var ccPrefix = countryCode.Trim().ToUpperInvariant() + "-";
                var hasOtherCountry = existing.Any(p =>
                    p.Rules.Any(r => r.RuleCode.Length >= 3 && r.RuleCode[2] == '-'
                        && !r.RuleCode.StartsWith(ccPrefix, StringComparison.OrdinalIgnoreCase)));
                if (hasOtherCountry)
                {
                    await entitlements.EnsureFeatureAsync(tenantId, EntitlementFeature.MultiCountryPacks, ct: ct).ConfigureAwait(false);
                }
            }

            var result = await provisioner.ProvisionAsync(tenantId, countryCode, actor, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })).DisableAntiforgery();

        tenants.MapGet("/contractors/{contractorOrgId}/payment-clearance", (
            string tenantId,
            string contractorOrgId,
            string? period,
            HttpContext http,
            PaymentClearanceEvaluator evaluator,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            if (!GatePassEndpoints.IsHostWideReader(actor, tenantId))
            {
                GatePassEndpoints.EnsureContractorOwnsResource(actor, contractorOrgId);
            }

            var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
            if (entitlements is not null)
            {
                await entitlements.EnsureFeatureAsync(tenantId, EntitlementFeature.MonthlyComplianceAndErpClearance, ct: ct).ConfigureAwait(false);
            }

            return await ProjectionETagHelper.ExecuteWithETagAsync(
                http,
                tenantId,
                scopeKey: $"pay:{contractorOrgId}:{period ?? "current"}",
                () => evaluator.EvaluateAsync(tenantId, contractorOrgId, period, ct: ct),
                ct).ConfigureAwait(false);
        }));

        tenants.MapGet("/exports/ap-clearance.csv", (
            string tenantId,
            string? template,
            string? period,
            HttpContext http,
            IGatePassReadStore readStore,
            PaymentClearanceEvaluator evaluator,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var rows = await LoadApClearanceRowsAsync(tenantId, http, readStore, evaluator, ct).ConfigureAwait(false);
            if (rows is null)
            {
                return Results.Forbid();
            }

            var tpl = string.IsNullOrWhiteSpace(template) ? "tango" : template.Trim().ToLowerInvariant();
            var csv = Exports.ApErpExportBuilder.BuildCsv(tpl, rows);
            return Results.File(
                System.Text.Encoding.UTF8.GetBytes(csv),
                "text/csv; charset=utf-8",
                $"ap-clearance-{tpl}-{tenantId}.csv");
        }));

        tenants.MapGet("/exports/ap-clearance.json", (
            string tenantId,
            string? template,
            string? period,
            HttpContext http,
            IGatePassReadStore readStore,
            PaymentClearanceEvaluator evaluator,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var rows = await LoadApClearanceRowsAsync(tenantId, http, readStore, evaluator, ct).ConfigureAwait(false);
            if (rows is null)
            {
                return Results.Forbid();
            }

            var tpl = string.IsNullOrWhiteSpace(template) ? "sap" : template.Trim().ToLowerInvariant();
            return Results.Ok(new
            {
                tenantId,
                template = tpl,
                items = Exports.ApErpExportBuilder.BuildJsonItems(tpl, rows)
            });
        }));
    }

    private static async Task<IReadOnlyList<(ContractorOrgView Org, PaymentClearanceDecision Decision)>?> LoadApClearanceRowsAsync(
        string tenantId,
        HttpContext http,
        IGatePassReadStore readStore,
        PaymentClearanceEvaluator evaluator,
        CancellationToken ct)
    {
        var actor = http.User.ToTenantActorContext();
        TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
        if (!GatePassEndpoints.IsHostWideReader(actor, tenantId))
        {
            return null;
        }

        var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
        if (entitlements is not null)
        {
            await entitlements.EnsureFeatureAsync(tenantId, EntitlementFeature.MonthlyComplianceAndErpClearance, ct: ct).ConfigureAwait(false);
        }

        var period = http.Request.Query["period"].FirstOrDefault();
        var orgs = await readStore.GetContractorOrgsAsync(tenantId, ct).ConfigureAwait(false);
        var rows = new List<(ContractorOrgView Org, PaymentClearanceDecision Decision)>(orgs.Count);
        foreach (var org in orgs)
        {
            var decision = await evaluator.EvaluateAsync(tenantId, org.ContractorOrgId, period, ct: ct).ConfigureAwait(false);
            rows.Add((org, decision));
        }

        return rows;
    }
}
