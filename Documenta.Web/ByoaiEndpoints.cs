using Documenta.Domain.Tenancy;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

internal static class ByoaiEndpoints
{
    public static void MapByoaiApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var tenants = apiV1.MapGroup("/tenants/{tenantId}/ai")
            .RequireAuthorization(auth);

        tenants.MapGet("/config", (
            string tenantId,
            HttpContext http,
            TenantAiConfigService aiConfigService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureComplianceReviewer(actor, tenantId);
            var view = await aiConfigService.GetViewAsync(tenantId, ct).ConfigureAwait(false);
            return Results.Ok(view);
        }));

        tenants.MapPut("/config", (
            string tenantId,
            UpdateTenantAiConfigRequest req,
            HttpContext http,
            TenantAiConfigService aiConfigService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var view = await aiConfigService.SaveTenantConfigAsync(tenantId, req, actor, ct).ConfigureAwait(false);
            return Results.Ok(view);
        })).DisableAntiforgery();

        tenants.MapDelete("/config", (
            string tenantId,
            HttpContext http,
            TenantAiConfigService aiConfigService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var view = await aiConfigService.ResetTenantConfigAsync(tenantId, actor, ct).ConfigureAwait(false);
            return Results.Ok(view);
        })).DisableAntiforgery();

        tenants.MapPost("/test", (
            string tenantId,
            HttpContext http,
            PluggableDocumentPreVerifier verifier,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
            var result = await verifier.TestConnectionAsync(tenantId, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })).DisableAntiforgery();

        tenants.MapGet("/usage", (
            string tenantId,
            string? period,
            HttpContext http,
            TenantAiConfigService aiConfigService,
            AiTokenOptimizer optimizer,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureComplianceReviewer(actor, tenantId);
            var eff = await aiConfigService.ResolveEffectiveAsync(tenantId, ct).ConfigureAwait(false);
            var usage = optimizer.GetMonthlyUsage(tenantId, eff.MonthlyTokenBudget, period);
            return Results.Ok(usage);
        }));
    }
}
