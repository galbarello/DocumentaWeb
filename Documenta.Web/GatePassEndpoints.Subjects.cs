using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Observability;
using Documenta.Infrastructure.Storage;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

internal static partial class GatePassEndpoints
{
    private static void MapContractorRoutes(RouteGroupBuilder tenants)
    {
        // --- Contractor Organizations & Solo Contractors ---
        tenants.MapGet("/contractors", (
            string tenantId,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var scopeOrg = !IsHostWideReader(actor, tenantId) && !string.IsNullOrWhiteSpace(actor.ContractorOrgId)
                ? actor.ContractorOrgId
                : string.Empty;
            return await ProjectionETagHelper.ExecuteWithETagAsync(
                http,
                tenantId,
                scopeKey: $"contractors:{scopeOrg}",
                async () =>
                {
                    var all = await readStore.GetContractorOrgsAsync(tenantId, ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(scopeOrg))
                    {
                        all = all.Where(o => string.Equals(o.ContractorOrgId, scopeOrg, StringComparison.OrdinalIgnoreCase)).ToList();
                    }

                    return all;
                },
                ct).ConfigureAwait(false);
        }));

        tenants.MapPost("/contractors", (
            string tenantId,
            RegisterContractorRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureSiteEntitlementAsync(http, tenantId, readStore, req.AllowedSiteIds, ct).ConfigureAwait(false);
            var id = Guid.NewGuid();
            await sender.SendAsync(new RegisterContractorOrgCommand(
                id, tenantId, req.ContractorOrgId, req.Name, req.TaxId ?? string.Empty,
                req.IsIndependent, req.AllowedSiteIds ?? [], req.ContractStartUtc, req.ContractEndUtc, actor), ct);
            var org = await readStore.GetContractorOrgAsync(tenantId, req.ContractorOrgId, ct);
            return Results.Created($"/api/v1/tenants/{tenantId}/contractors/{id}", org);
        })).DisableAntiforgery();

        tenants.MapPost("/contractors/solo", (
            string tenantId,
            RegisterSoloRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureSubjectEntitlementAsync(http, tenantId, readStore, req.AllowedSiteIds, ct).ConfigureAwait(false);
            var orgAggregateId = Guid.NewGuid();
            var workerId = Guid.NewGuid();
            await sender.SendAsync(new RegisterSoloContractorCommand(
                orgAggregateId, workerId, tenantId, req.ContractorOrgId, req.FullName, req.TaxId ?? string.Empty,
                req.DocumentNumber, req.AllowedSiteIds ?? [], req.AssignedProfileCodes ?? [],
                req.ContractStartUtc, req.ContractEndUtc, req.PhotoStorageKey, actor), ct);
            var org = await readStore.GetContractorOrgAsync(tenantId, req.ContractorOrgId, ct);
            var worker = await readStore.GetWorkerByIdAsync(tenantId, workerId, ct);
            return Results.Created($"/api/v1/tenants/{tenantId}/workers/{workerId}", new { ContractorOrg = org, Worker = worker });
        })).DisableAntiforgery();

        tenants.MapPost("/contractors/{contractorAggregateId:guid}/status", (
            string tenantId,
            Guid contractorAggregateId,
            ChangeSubjectStatusRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var orgs = await readStore.GetContractorOrgsAsync(tenantId, ct);
            var current = orgs.FirstOrDefault(o => o.Id == contractorAggregateId)
                ?? throw new AggregateNotFoundException(contractorAggregateId);
            await sender.SendAsync(new ChangeContractorOrgStatusCommand(
                contractorAggregateId, tenantId, req.ExpectedVersion ?? current.Version, req.Status, req.Reason, actor), ct);
            return Results.Ok(await readStore.GetContractorOrgAsync(tenantId, current.ContractorOrgId, ct));
        })).DisableAntiforgery();

    }

    private static void MapWorkerRoutes(RouteGroupBuilder tenants)
    {
        // --- Workers ---
        tenants.MapGet("/workers", (
            string tenantId,
            string? contractorOrgId,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var effectiveOrg = ResolveEffectiveContractorOrgFilter(actor, tenantId, contractorOrgId);
            return await ProjectionETagHelper.ExecuteWithETagAsync(
                http,
                tenantId,
                scopeKey: $"workers:{effectiveOrg ?? "*"}",
                () => readStore.GetWorkersAsync(tenantId, effectiveOrg, ct),
                ct).ConfigureAwait(false);
        }));

        tenants.MapPost("/workers", (
            string tenantId,
            RegisterWorkerRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureSubjectEntitlementAsync(http, tenantId, readStore, null, ct).ConfigureAwait(false);
            var id = Guid.NewGuid();
            await sender.SendAsync(new RegisterWorkerCommand(
                id, tenantId, req.ContractorOrgId, req.FullName, req.DocumentNumber,
                req.AssignedProfileCodes ?? [], req.PhotoStorageKey, actor), ct);
            return Results.Created($"/api/v1/tenants/{tenantId}/workers/{id}", await readStore.GetWorkerByIdAsync(tenantId, id, ct));
        })).DisableAntiforgery();

        tenants.MapGet("/workers/{workerId:guid}/clearance", (
            string tenantId,
            Guid workerId,
            string? siteId,
            HttpContext http,
            IGatePassReadStore readStore,
            ClearanceEvaluator evaluator,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var worker = await readStore.GetWorkerByIdAsync(tenantId, workerId, ct);
            if (worker is not null && !IsHostWideReader(actor, tenantId))
            {
                EnsureContractorOwnsResource(actor, worker.ContractorOrgId);
            }
            var decision = worker is not null
                ? await evaluator.EvaluateWorkerAsync(worker, siteId, ct: ct)
                : await evaluator.EvaluateWorkerAsync(tenantId, workerId, siteId, ct: ct);
            return Results.Ok(decision);
        }));

        tenants.MapPost("/workers/{workerId:guid}/status", (
            string tenantId,
            Guid workerId,
            ChangeSubjectStatusRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var current = await readStore.GetWorkerByIdAsync(tenantId, workerId, ct)
                ?? throw new AggregateNotFoundException(workerId);
            await sender.SendAsync(new ChangeWorkerStatusCommand(
                workerId, tenantId, req.ExpectedVersion ?? current.Version, req.Status, req.Reason, actor), ct);
            return Results.Ok(await readStore.GetWorkerByIdAsync(tenantId, workerId, ct));
        })).DisableAntiforgery();

        tenants.MapPost("/workers/{workerId:guid}/waivers", (
            string tenantId,
            Guid workerId,
            GrantWaiverRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var current = await readStore.GetWorkerByIdAsync(tenantId, workerId, ct)
                ?? throw new AggregateNotFoundException(workerId);
            await sender.SendAsync(new GrantWorkerWaiverCommand(
                workerId, tenantId, req.ExpectedVersion ?? current.Version, req.RuleCode, req.ExpiresAtUtc, req.Justification, actor), ct);
            return Results.Ok(await readStore.GetWorkerByIdAsync(tenantId, workerId, ct));
        })).DisableAntiforgery();

    }

    private static void MapEquipmentRoutes(RouteGroupBuilder tenants)
    {
        // --- Equipment ---
        tenants.MapGet("/equipment", (
            string tenantId,
            string? contractorOrgId,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var effectiveOrg = ResolveEffectiveContractorOrgFilter(actor, tenantId, contractorOrgId);
            return await ProjectionETagHelper.ExecuteWithETagAsync(
                http,
                tenantId,
                scopeKey: $"equipment:{effectiveOrg ?? "*"}",
                () => readStore.GetEquipmentAsync(tenantId, effectiveOrg, ct),
                ct).ConfigureAwait(false);
        }));

        tenants.MapPost("/equipment", (
            string tenantId,
            RegisterEquipmentRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            await EnsureSubjectEntitlementAsync(http, tenantId, readStore, null, ct).ConfigureAwait(false);
            var id = Guid.NewGuid();
            await sender.SendAsync(new RegisterEquipmentCommand(
                id, tenantId, req.ContractorOrgId, req.AssetCategory, req.SerialNumber, req.Label,
                req.AssignedProfileCodes ?? [], actor), ct);
            return Results.Created($"/api/v1/tenants/{tenantId}/equipment/{id}", await readStore.GetEquipmentByIdAsync(tenantId, id, ct));
        })).DisableAntiforgery();

        tenants.MapGet("/equipment/{equipmentId:guid}/clearance", (
            string tenantId,
            Guid equipmentId,
            string? siteId,
            HttpContext http,
            IGatePassReadStore readStore,
            ClearanceEvaluator evaluator,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var equipment = await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct);
            if (equipment is not null && !IsHostWideReader(actor, tenantId))
            {
                EnsureContractorOwnsResource(actor, equipment.ContractorOrgId);
            }
            var decision = equipment is not null
                ? await evaluator.EvaluateEquipmentAsync(equipment, siteId, ct: ct)
                : await evaluator.EvaluateEquipmentAsync(tenantId, equipmentId, siteId, ct: ct);
            return Results.Ok(decision);
        }));

        tenants.MapPost("/equipment/{equipmentId:guid}/status", (
            string tenantId,
            Guid equipmentId,
            ChangeEquipmentStatusRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var current = await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct)
                ?? throw new AggregateNotFoundException(equipmentId);
            await sender.SendAsync(new ChangeEquipmentStatusCommand(
                equipmentId, tenantId, req.ExpectedVersion ?? current.Version, req.Status, req.Reason, actor), ct);
            return Results.Ok(await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct));
        })).DisableAntiforgery();

        tenants.MapPost("/equipment/{equipmentId:guid}/waivers", (
            string tenantId,
            Guid equipmentId,
            GrantWaiverRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var current = await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct)
                ?? throw new AggregateNotFoundException(equipmentId);
            await sender.SendAsync(new GrantEquipmentWaiverCommand(
                equipmentId, tenantId, req.ExpectedVersion ?? current.Version, req.RuleCode, req.ExpiresAtUtc, req.Justification, actor), ct);
            return Results.Ok(await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct));
        })).DisableAntiforgery();

    }

    private static async Task EnsureSiteEntitlementAsync(
        HttpContext http,
        string tenantId,
        IGatePassReadStore readStore,
        IReadOnlyList<string>? requestedSiteIds,
        CancellationToken ct)
    {
        var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
        if (entitlements is null)
        {
            return;
        }

        var orgs = await readStore.GetContractorOrgsAsync(tenantId, ct).ConfigureAwait(false);
        var existingSites = orgs.SelectMany(o => o.AllowedSiteIds)
            .Concat(requestedSiteIds ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var workers = await readStore.GetWorkersAsync(tenantId, cancellationToken: ct).ConfigureAwait(false);
        var equip = await readStore.GetEquipmentAsync(tenantId, cancellationToken: ct).ConfigureAwait(false);
        var activeCount = workers.Count(w => w.Status == SubjectStatus.Active) + equip.Count(e => e.Status != EquipmentStatus.Revoked);
        await entitlements.EnsureSubjectAndSiteQuotaAsync(
            tenantId,
            Math.Max(0, activeCount - 1),
            requestedSiteIds,
            existingSites,
            ct: ct).ConfigureAwait(false);
    }

    private static async Task EnsureSubjectEntitlementAsync(
        HttpContext http,
        string tenantId,
        IGatePassReadStore readStore,
        IReadOnlyList<string>? requestedSiteIds,
        CancellationToken ct)
    {
        var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
        if (entitlements is null)
        {
            return;
        }

        var workers = await readStore.GetWorkersAsync(tenantId, cancellationToken: ct).ConfigureAwait(false);
        var equip = await readStore.GetEquipmentAsync(tenantId, cancellationToken: ct).ConfigureAwait(false);
        var activeCount = workers.Count(w => w.Status == SubjectStatus.Active) + equip.Count(e => e.Status != EquipmentStatus.Revoked);
        var orgs = await readStore.GetContractorOrgsAsync(tenantId, ct).ConfigureAwait(false);
        var existingSites = orgs.SelectMany(o => o.AllowedSiteIds)
            .Concat(requestedSiteIds ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        await entitlements.EnsureSubjectAndSiteQuotaAsync(tenantId, activeCount, requestedSiteIds, existingSites, ct: ct).ConfigureAwait(false);
    }
}
