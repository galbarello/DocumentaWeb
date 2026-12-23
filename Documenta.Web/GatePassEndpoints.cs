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
    public static void MapGatePassApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var tenants = apiV1.MapGroup("/tenants/{tenantId}")
            .RequireAuthorization(auth);

        MapSummaryAndProfileRoutes(tenants);
        MapContractorRoutes(tenants);
        MapWorkerRoutes(tenants);
        MapEquipmentRoutes(tenants);
        MapCredentialRoutes(tenants);
        MapExpiryAlertRoutes(tenants);
    }

    private static void MapSummaryAndProfileRoutes(RouteGroupBuilder tenants)
    {
        // --- Summary ---
        tenants.MapGet("/summary", (
            string tenantId,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            return await ProjectionETagHelper.ExecuteWithETagAsync(
                http,
                tenantId,
                scopeKey: "summary",
                () => readStore.GetSummaryAsync(tenantId, ct),
                ct).ConfigureAwait(false);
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
            return await ProjectionETagHelper.ExecuteWithETagAsync(
                http,
                tenantId,
                scopeKey: "profiles",
                () => readStore.GetProfilesAsync(tenantId, ct),
                ct).ConfigureAwait(false);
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
                    req.RequiresExpiryDate, req.WarningDaysBeforeExpiry, req.Mandatory, actor,
                    req.Periodicity, req.DueDayOfMonth, req.GraceDays),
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
            return Results.Json(new { Code = ex.Name, Error = Localization.DomainErrorLocalizer.Localize(ex.Name, ex.Message) }, statusCode: StatusCodes.Status403Forbidden);
        }
        catch (DomainError ex) when (ex.Name == "alert-not-found")
        {
            return Results.NotFound(new { Code = ex.Name, Error = Localization.DomainErrorLocalizer.Localize(ex.Name, ex.Message) });
        }
        catch (DomainError ex) when (ex.Name is "four-eyes-violation" or "clearance-denied")
        {
            DocumentaTelemetry.SecurityDenied.Add(1, new KeyValuePair<string, object?>("code", ex.Name));
            return Results.Json(new { Code = ex.Name, Error = Localization.DomainErrorLocalizer.Localize(ex.Name, ex.Message) }, statusCode: StatusCodes.Status409Conflict);
        }
        catch (DomainError ex)
        {
            return Results.BadRequest(new { Code = ex.Name, Error = Localization.DomainErrorLocalizer.Localize(ex.Name, ex.Message) });
        }
        catch (AggregateNotFoundException ex)
        {
            return Results.NotFound(new { Code = "not-found", Error = Localization.DomainErrorLocalizer.Localize("not-found", ex.Message) });
        }
        catch (ConcurrencyException ex)
        {
            return Results.Json(new { Code = "concurrency-conflict", Error = Localization.DomainErrorLocalizer.Localize("concurrency-conflict", ex.Message) }, statusCode: StatusCodes.Status409Conflict);
        }
    }

}
