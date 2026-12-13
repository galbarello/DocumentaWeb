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
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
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

            var decision = await evaluator.EvaluateAsync(tenantId, contractorOrgId, period, ct: ct).ConfigureAwait(false);
            return Results.Ok(decision);
        }));
    }
}
