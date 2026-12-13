using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

internal static class GateQrAndScanEndpoints
{
    public static void MapGatePassJwks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/.well-known/gate-jwks/{tenantId}", (
            string tenantId,
            HttpContext http,
            GateQrTokenService tokenService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var jwks = await tokenService.GetJwksAsync(tenantId, createIfMissing: false, ct).ConfigureAwait(false);
            http.Response.Headers.CacheControl = "public, max-age=30";
            return Results.Ok(jwks);
        })).AllowAnonymous();
    }

    public static void MapGatePassPhase3ApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var tenants = apiV1.MapGroup("/tenants/{tenantId}")
            .RequireAuthorization(auth);

        // --- Offline Scanner Revocations & Active Badge Versions ---
        tenants.MapGet("/gate/revocations", (
            string tenantId,
            HttpContext http,
            GateCheckService gateCheckService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            EnsureHostWideReader(actor, tenantId);
            var revocations = await gateCheckService.GetRevocationsAsync(tenantId, ct).ConfigureAwait(false);

            long maxTicks = 0;
            foreach (var s in revocations.AllSubjects)
            {
                if (s.UpdatedAtUtc.Ticks > maxTicks)
                {
                    maxTicks = s.UpdatedAtUtc.Ticks;
                }
            }

            var etag = $"W/\"{revocations.AllSubjects.Count}-{revocations.RevokedOrInactive.Count}-{maxTicks}\"";
            http.Response.Headers.ETag = etag;
            http.Response.Headers.CacheControl = "private, max-age=5";
            if (string.Equals(http.Request.Headers.IfNoneMatch.ToString(), etag, StringComparison.Ordinal))
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            return Results.Ok(revocations);
        }));

        // --- Worker Signed QR Endpoints ---
        tenants.MapGet("/workers/{workerId:guid}/qr", (
            string tenantId,
            Guid workerId,
            string? siteId,
            HttpContext http,
            IGatePassReadStore readStore,
            GateQrTokenService tokenService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureWorkerQrAccessAsync(actor, tenantId, workerId, readStore, ct).ConfigureAwait(false);
            var tokenResult = await tokenService.IssueWorkerQrTokenAsync(tenantId, workerId, siteId, ct: ct)
                .ConfigureAwait(false);
            return Results.Ok(tokenResult);
        }));

        tenants.MapGet("/workers/{workerId:guid}/qr.svg", (
            string tenantId,
            Guid workerId,
            string? siteId,
            HttpContext http,
            IGatePassReadStore readStore,
            GateQrTokenService tokenService,
            GateQrRenderer renderer,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureWorkerQrAccessAsync(actor, tenantId, workerId, readStore, ct).ConfigureAwait(false);
            var tokenResult = await tokenService.IssueWorkerQrTokenAsync(tenantId, workerId, siteId, ct: ct)
                .ConfigureAwait(false);
            var svg = renderer.RenderSvg(tokenResult.Token);
            return Results.Content(svg, "image/svg+xml");
        }));

        tenants.MapGet("/workers/{workerId:guid}/qr.png", (
            string tenantId,
            Guid workerId,
            string? siteId,
            HttpContext http,
            IGatePassReadStore readStore,
            GateQrTokenService tokenService,
            GateQrRenderer renderer,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureWorkerQrAccessAsync(actor, tenantId, workerId, readStore, ct).ConfigureAwait(false);
            var tokenResult = await tokenService.IssueWorkerQrTokenAsync(tenantId, workerId, siteId, ct: ct)
                .ConfigureAwait(false);
            var png = renderer.RenderPng(tokenResult.Token);
            return Results.File(png, "image/png");
        }));

        // --- Equipment Signed QR Endpoints ---
        tenants.MapGet("/equipment/{equipmentId:guid}/qr", (
            string tenantId,
            Guid equipmentId,
            string? siteId,
            HttpContext http,
            IGatePassReadStore readStore,
            GateQrTokenService tokenService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureEquipmentQrAccessAsync(actor, tenantId, equipmentId, readStore, ct).ConfigureAwait(false);
            var tokenResult = await tokenService.IssueEquipmentQrTokenAsync(tenantId, equipmentId, siteId, ct: ct)
                .ConfigureAwait(false);
            return Results.Ok(tokenResult);
        }));

        tenants.MapGet("/equipment/{equipmentId:guid}/qr.svg", (
            string tenantId,
            Guid equipmentId,
            string? siteId,
            HttpContext http,
            IGatePassReadStore readStore,
            GateQrTokenService tokenService,
            GateQrRenderer renderer,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureEquipmentQrAccessAsync(actor, tenantId, equipmentId, readStore, ct).ConfigureAwait(false);
            var tokenResult = await tokenService.IssueEquipmentQrTokenAsync(tenantId, equipmentId, siteId, ct: ct)
                .ConfigureAwait(false);
            var svg = renderer.RenderSvg(tokenResult.Token);
            return Results.Content(svg, "image/svg+xml");
        }));

        tenants.MapGet("/equipment/{equipmentId:guid}/qr.png", (
            string tenantId,
            Guid equipmentId,
            string? siteId,
            HttpContext http,
            IGatePassReadStore readStore,
            GateQrTokenService tokenService,
            GateQrRenderer renderer,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureEquipmentQrAccessAsync(actor, tenantId, equipmentId, readStore, ct).ConfigureAwait(false);
            var tokenResult = await tokenService.IssueEquipmentQrTokenAsync(tenantId, equipmentId, siteId, ct: ct)
                .ConfigureAwait(false);
            var png = renderer.RenderPng(tokenResult.Token);
            return Results.File(png, "image/png");
        }));

        // --- Online Gate Scan & Offline Scan Sync ---
        tenants.MapPost("/gate/scan", (
            string tenantId,
            GateScanRequest req,
            HttpContext http,
            GateCheckService gateCheckService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var result = await gateCheckService.ScanAsync(tenantId, req, actor, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })).DisableAntiforgery();

        tenants.MapPost("/gate/scans/sync", (
            string tenantId,
            OfflineScanSyncRequest req,
            HttpContext http,
            GateCheckService gateCheckService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var result = await gateCheckService.SyncOfflineScansAsync(tenantId, req, actor, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })).DisableAntiforgery();

        // --- Gate Logs & Live On-Site Muster List ---
        tenants.MapGet("/gate/logs", (
            string tenantId,
            string? siteId,
            GateDirection? direction,
            RuleSubjectScope? subjectScope,
            string? subjectId,
            int? limit,
            HttpContext http,
            GateCheckService gateCheckService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            EnsureHostWideReader(actor, tenantId);
            var result = await gateCheckService
                .GetGateLogsAsync(tenantId, siteId, direction, subjectScope, subjectId, limit ?? 200, ct)
                .ConfigureAwait(false);
            return Results.Ok(result);
        }));

        tenants.MapGet("/gate/muster", (
            string tenantId,
            string? siteId,
            RuleSubjectScope? subjectScope,
            HttpContext http,
            GateCheckService gateCheckService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            EnsureHostWideReader(actor, tenantId);
            var result = await gateCheckService.GetMusterAsync(tenantId, siteId, subjectScope, ct).ConfigureAwait(false);
            return Results.Ok(result);
        }));
    }

    private static void EnsureHostWideReader(TenantActorContext actor, string tenantId)
    {
        TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
        if (!GatePassEndpoints.IsHostWideReader(actor, tenantId))
        {
            throw DomainError.Named(
                "tenant-forbidden",
                "Actor '{0}' is not authorized to read host-wide gate records for tenant '{1}'.",
                actor.ActorId,
                tenantId);
        }
    }

    private static async Task EnsureWorkerQrAccessAsync(
        TenantActorContext actor,
        string tenantId,
        Guid workerId,
        IGatePassReadStore readStore,
        CancellationToken ct)
    {
        TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
        var worker = await readStore.GetWorkerByIdAsync(tenantId, workerId, ct).ConfigureAwait(false);
        if (worker is not null && !GatePassEndpoints.IsHostWideReader(actor, tenantId))
        {
            GatePassEndpoints.EnsureContractorOwnsResource(actor, worker.ContractorOrgId);
        }
    }

    private static async Task EnsureEquipmentQrAccessAsync(
        TenantActorContext actor,
        string tenantId,
        Guid equipmentId,
        IGatePassReadStore readStore,
        CancellationToken ct)
    {
        TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
        var equipment = await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct).ConfigureAwait(false);
        if (equipment is not null && !GatePassEndpoints.IsHostWideReader(actor, tenantId))
        {
            GatePassEndpoints.EnsureContractorOwnsResource(actor, equipment.ContractorOrgId);
        }
    }
}
