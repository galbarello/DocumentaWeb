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

internal static class GatePassEndpoints
{
    public static void MapGatePassApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var tenants = apiV1.MapGroup("/tenants/{tenantId}")
            .RequireAuthorization(auth);

        // --- Summary ---
        tenants.MapGet("/summary", (
            string tenantId,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var summary = await readStore.GetSummaryAsync(tenantId, ct);
            return Results.Ok(summary);
        }));

        // --- Compliance Profiles ---
        tenants.MapGet("/profiles", (
            string tenantId,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            return Results.Ok(await readStore.GetProfilesAsync(tenantId, ct));
        }));

        tenants.MapPost("/profiles", (
            string tenantId,
            CreateProfileRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var id = Guid.NewGuid();
            await sender.SendAsync(
                new CreateComplianceProfileCommand(id, tenantId, req.Code, req.Name, req.Description ?? string.Empty, actor),
                ct);
            var created = await readStore.GetProfileByIdAsync(tenantId, id, ct);
            return Results.Created($"/api/v1/tenants/{tenantId}/profiles/{id}", created);
        })).DisableAntiforgery();

        tenants.MapPost("/profiles/{profileId:guid}/rules", (
            string tenantId,
            Guid profileId,
            AddRuleRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var expectedVersion = await ResolveProfileVersionAsync(readStore, tenantId, profileId, req.ExpectedVersion, ct);
            await sender.SendAsync(
                new AddComplianceRuleCommand(
                    profileId, tenantId, expectedVersion,
                    req.RuleCode, req.DisplayName, req.AppliesTo,
                    req.RequiresExpiryDate, req.WarningDaysBeforeExpiry, req.Mandatory, actor),
                ct);
            return Results.Ok(await readStore.GetProfileByIdAsync(tenantId, profileId, ct));
        })).DisableAntiforgery();

        tenants.MapDelete("/profiles/{profileId:guid}/rules/{ruleCode}", (
            string tenantId,
            Guid profileId,
            string ruleCode,
            int? expectedVersion,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var version = await ResolveProfileVersionAsync(readStore, tenantId, profileId, expectedVersion, ct);
            await sender.SendAsync(new RemoveComplianceRuleCommand(profileId, tenantId, version, ruleCode, actor), ct);
            return Results.Ok(await readStore.GetProfileByIdAsync(tenantId, profileId, ct));
        })).DisableAntiforgery();

        // --- Contractor Organizations & Solo Contractors ---
        tenants.MapGet("/contractors", (
            string tenantId,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var all = await readStore.GetContractorOrgsAsync(tenantId, ct);
            if (!IsHostWideReader(actor, tenantId) && !string.IsNullOrWhiteSpace(actor.ContractorOrgId))
            {
                all = all.Where(o => string.Equals(o.ContractorOrgId, actor.ContractorOrgId, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return Results.Ok(all);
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
            return Results.Ok(await readStore.GetWorkersAsync(tenantId, effectiveOrg, ct));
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
            var decision = await evaluator.EvaluateWorkerAsync(tenantId, workerId, siteId, ct: ct);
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
            return Results.Ok(await readStore.GetEquipmentAsync(tenantId, effectiveOrg, ct));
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
            var decision = await evaluator.EvaluateEquipmentAsync(tenantId, equipmentId, siteId, ct: ct);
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

        // --- Credentials ---
        tenants.MapGet("/credentials", (
            string tenantId,
            string? contractorOrgId,
            CredentialStatus? status,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var effectiveOrg = ResolveEffectiveContractorOrgFilter(actor, tenantId, contractorOrgId);
            return Results.Ok(await readStore.GetCredentialsAsync(tenantId, effectiveOrg, status, ct));
        }));

        tenants.MapPost("/credentials", (
            string tenantId,
            SubmitCredentialRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var id = Guid.NewGuid();
            await sender.SendAsync(new SubmitCredentialCommand(
                id, tenantId, req.ContractorOrgId, req.SubjectScope, req.SubjectId, req.RuleCode,
                req.StorageKey, req.Sha256Hex, req.FileName, req.ContentType, req.PolicyNumber,
                req.IssuedAtUtc, req.ExpiresAtUtc, actor), ct);
            return Results.Created($"/api/v1/tenants/{tenantId}/credentials/{id}", await readStore.GetCredentialByIdAsync(tenantId, id, ct));
        })).DisableAntiforgery();

        tenants.MapPost("/credentials/{credentialId:guid}/approve", (
            string tenantId,
            Guid credentialId,
            ApproveCredentialRequest? req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var current = await readStore.GetCredentialByIdAsync(tenantId, credentialId, ct)
                ?? throw new AggregateNotFoundException(credentialId);
            await sender.SendAsync(new ApproveCredentialCommand(
                credentialId, tenantId, req?.ExpectedVersion ?? current.Version, req?.VerifiedExpiresAtUtc, req?.Notes, actor), ct);
            return Results.Ok(await readStore.GetCredentialByIdAsync(tenantId, credentialId, ct));
        })).DisableAntiforgery();

        tenants.MapPost("/credentials/{credentialId:guid}/reject", (
            string tenantId,
            Guid credentialId,
            RejectOrRevokeCredentialRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var current = await readStore.GetCredentialByIdAsync(tenantId, credentialId, ct)
                ?? throw new AggregateNotFoundException(credentialId);
            await sender.SendAsync(new RejectCredentialCommand(
                credentialId, tenantId, req.ExpectedVersion ?? current.Version, req.Reason, actor), ct);
            return Results.Ok(await readStore.GetCredentialByIdAsync(tenantId, credentialId, ct));
        })).DisableAntiforgery();

        tenants.MapPost("/credentials/{credentialId:guid}/revoke", (
            string tenantId,
            Guid credentialId,
            RejectOrRevokeCredentialRequest req,
            HttpContext http,
            ISender sender,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var current = await readStore.GetCredentialByIdAsync(tenantId, credentialId, ct)
                ?? throw new AggregateNotFoundException(credentialId);
            await sender.SendAsync(new RevokeCredentialCommand(
                credentialId, tenantId, req.ExpectedVersion ?? current.Version, req.Reason, actor), ct);
            return Results.Ok(await readStore.GetCredentialByIdAsync(tenantId, credentialId, ct));
        })).DisableAntiforgery();

        // --- Proactive Expiry Alerts (30 / 14 / 7 / 1 Days + Expired) ---
        tenants.MapGet("/alerts/expiry", (
            string tenantId,
            string? contractorOrgId,
            ExpiryAlertBucket? bucket,
            bool? includeAcknowledged,
            HttpContext http,
            IExpiryAlertStore alertStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            var effectiveOrg = ResolveEffectiveContractorOrgFilter(actor, tenantId, contractorOrgId);
            var alerts = await alertStore.GetAlertsAsync(
                tenantId, effectiveOrg, bucket, includeAcknowledged ?? false, ct);
            return Results.Ok(alerts);
        }));

        tenants.MapPost("/alerts/expiry/sweep", (
            string tenantId,
            HttpContext http,
            ExpiryAlertEvaluator evaluator,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureComplianceReviewer(actor, tenantId);
            var result = await evaluator.SweepTenantAsync(tenantId, ct: ct);
            return Results.Ok(result);
        })).DisableAntiforgery();

        tenants.MapPost("/alerts/expiry/{alertId:guid}/acknowledge", (
            string tenantId,
            Guid alertId,
            HttpContext http,
            ExpiryAlertEvaluator evaluator,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var updated = await evaluator.AcknowledgeAsync(tenantId, alertId, actor, ct);
            return Results.Ok(updated);
        })).DisableAntiforgery();
    }

    private static async Task<int> ResolveProfileVersionAsync(
        IGatePassReadStore readStore,
        string tenantId,
        Guid profileId,
        int? explicitVersion,
        CancellationToken ct)
    {
        if (explicitVersion.HasValue)
        {
            return explicitVersion.Value;
        }

        var profile = await readStore.GetProfileByIdAsync(tenantId, profileId, ct).ConfigureAwait(false)
            ?? throw new AggregateNotFoundException(profileId);
        return profile.Version;
    }

    internal static bool IsHostWideReader(TenantActorContext actor, string tenantId) =>
        actor.IsPlatformAdmin
        || (string.Equals(actor.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
            && (actor.HasRole(GatePassRole.HostAdmin)
                || actor.HasRole(GatePassRole.HostComplianceReviewer)
                || actor.HasRole(GatePassRole.GateController)
                || actor.HasRole(GatePassRole.Auditor)));

    private static string? ResolveEffectiveContractorOrgFilter(TenantActorContext actor, string tenantId, string? requestedOrgId)
    {
        if (IsHostWideReader(actor, tenantId))
        {
            return requestedOrgId;
        }

        if (string.IsNullOrWhiteSpace(actor.ContractorOrgId))
        {
            throw DomainError.Named("tenant-forbidden", "Actor is not bound to a contractor organization.");
        }

        if (!string.IsNullOrWhiteSpace(requestedOrgId)
            && !string.Equals(requestedOrgId, actor.ContractorOrgId, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainError.Named("tenant-forbidden", "Cannot access resources belonging to another contractor organization.");
        }

        return actor.ContractorOrgId;
    }

    internal static void EnsureContractorOwnsResource(TenantActorContext actor, string resourceContractorOrgId)
    {
        if (string.IsNullOrWhiteSpace(actor.ContractorOrgId)
            || !string.Equals(actor.ContractorOrgId, resourceContractorOrgId, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainError.Named("tenant-forbidden", "Resource belongs to another contractor organization.");
        }
    }

    internal static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (DomainError ex) when (ex.Name == "tenant-forbidden")
        {
            DocumentaTelemetry.SecurityDenied.Add(1, new KeyValuePair<string, object?>("code", ex.Name));
            return Results.Json(new { Code = ex.Name, Error = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
        }
        catch (DomainError ex) when (ex.Name == "alert-not-found")
        {
            return Results.NotFound(new { Code = ex.Name, Error = ex.Message });
        }
        catch (DomainError ex) when (ex.Name is "four-eyes-violation" or "clearance-denied")
        {
            DocumentaTelemetry.SecurityDenied.Add(1, new KeyValuePair<string, object?>("code", ex.Name));
            return Results.Json(new { Code = ex.Name, Error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
        }
        catch (DomainError ex)
        {
            return Results.BadRequest(new { Code = ex.Name, Error = ex.Message });
        }
        catch (AggregateNotFoundException ex)
        {
            return Results.NotFound(new { Code = "not-found", Error = ex.Message });
        }
        catch (ConcurrencyException ex)
        {
            return Results.Json(new { Code = "concurrency-conflict", Error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
        }
    }

    internal sealed record CreateProfileRequest(string Code, string Name, string? Description);
    internal sealed record AddRuleRequest(
        string RuleCode,
        string DisplayName,
        RuleSubjectScope AppliesTo,
        bool RequiresExpiryDate = true,
        int WarningDaysBeforeExpiry = 30,
        bool Mandatory = true,
        int? ExpectedVersion = null);
    internal sealed record RegisterContractorRequest(
        string ContractorOrgId,
        string Name,
        string? TaxId,
        bool IsIndependent,
        IReadOnlyList<string>? AllowedSiteIds,
        DateTimeOffset? ContractStartUtc,
        DateTimeOffset? ContractEndUtc);
    internal sealed record RegisterSoloRequest(
        string ContractorOrgId,
        string FullName,
        string? TaxId,
        string DocumentNumber,
        IReadOnlyList<string>? AllowedSiteIds,
        IReadOnlyList<string>? AssignedProfileCodes,
        DateTimeOffset? ContractStartUtc,
        DateTimeOffset? ContractEndUtc,
        string? PhotoStorageKey);
    internal sealed record RegisterWorkerRequest(
        string ContractorOrgId,
        string FullName,
        string DocumentNumber,
        IReadOnlyList<string>? AssignedProfileCodes,
        string? PhotoStorageKey);
    internal sealed record RegisterEquipmentRequest(
        string ContractorOrgId,
        string AssetCategory,
        string SerialNumber,
        string Label,
        IReadOnlyList<string>? AssignedProfileCodes);
    internal sealed record ChangeSubjectStatusRequest(SubjectStatus Status, string Reason, int? ExpectedVersion = null);
    internal sealed record ChangeEquipmentStatusRequest(EquipmentStatus Status, string Reason, int? ExpectedVersion = null);
    internal sealed record GrantWaiverRequest(string RuleCode, DateTimeOffset ExpiresAtUtc, string Justification, int? ExpectedVersion = null);
    internal sealed record SubmitCredentialRequest(
        string ContractorOrgId,
        RuleSubjectScope SubjectScope,
        string SubjectId,
        string RuleCode,
        string StorageKey,
        string Sha256Hex,
        string FileName,
        string ContentType,
        string? PolicyNumber,
        DateTimeOffset IssuedAtUtc,
        DateTimeOffset? ExpiresAtUtc);
    internal sealed record ApproveCredentialRequest(DateTimeOffset? VerifiedExpiresAtUtc, string? Notes, int? ExpectedVersion = null);
    internal sealed record RejectOrRevokeCredentialRequest(string Reason, int? ExpectedVersion = null);
}
