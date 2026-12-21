using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

public sealed record CreateEmergencyWaiverRequestDto(
    Guid CredentialId,
    int? RequestedHours = null,
    string? Reason = null);

public sealed record ApproveEmergencyWaiverRequestDto(
    int? DurationHours = null,
    string? Justification = null);

public sealed record DenyEmergencyWaiverRequestDto(
    string Reason);

internal static class EmergencyWaiverEndpoints
{
    public static void MapEmergencyWaiverEndpoints(this RouteGroupBuilder apiV1, AuthorizeAttribute auth)
    {
        apiV1.MapGet("/tenants/{tenantId}/waiver-requests", (
            string tenantId,
            string? status,
            string? contractorOrgId,
            HttpContext http,
            IEmergencyWaiverRequestStore store,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);

            string? effectiveOrg = contractorOrgId;
            if (!GatePassEndpoints.IsHostWideReader(actor, tenantId))
            {
                if (string.IsNullOrWhiteSpace(actor.ContractorOrgId))
                {
                    return Results.Forbid();
                }

                effectiveOrg = actor.ContractorOrgId;
            }

            EmergencyWaiverRequestStatus? parsedStatus = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<EmergencyWaiverRequestStatus>(status, ignoreCase: true, out var s))
                {
                    throw DomainError.Named("invalid-waiver-status", $"Unknown waiver request status '{status}'.");
                }

                parsedStatus = s;
            }

            var items = await store.GetByTenantAsync(tenantId, parsedStatus, effectiveOrg, ct).ConfigureAwait(false);
            return Results.Ok(items);
        })).RequireAuthorization(auth);

        apiV1.MapPost("/tenants/{tenantId}/waiver-requests", (
            string tenantId,
            CreateEmergencyWaiverRequestDto body,
            HttpContext http,
            IGatePassReadStore readStore,
            IDocumentPreVerificationStore preVerifyStore,
            EmergencyWaiverEscalationService escalation,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);

            var cred = await readStore.GetCredentialByIdAsync(tenantId, body.CredentialId, ct).ConfigureAwait(false)
                ?? throw DomainError.Named("credential-not-found", $"Credential '{body.CredentialId}' was not found.");

            if (!GatePassEndpoints.IsHostWideReader(actor, tenantId))
            {
                GatePassEndpoints.EnsureContractorOwnsResource(actor, cred.ContractorOrgId);
            }

            var precheck = await preVerifyStore.GetAsync(tenantId, cred.Id, ct).ConfigureAwait(false);
            var mismatches = precheck?.Mismatches ?? [];
            var subjectLabel = await ResolveSubjectLabelAsync(readStore, tenantId, cred, ct).ConfigureAwait(false);

            var created = await escalation.RequestAsync(
                tenantId: tenantId,
                contractorOrgId: cred.ContractorOrgId,
                credentialId: cred.Id,
                subjectScope: cred.SubjectScope,
                subjectId: cred.SubjectId,
                subjectLabel: subjectLabel,
                ruleCode: cred.RuleCode,
                ruleDisplayName: cred.RuleCode,
                preCheckMismatches: mismatches,
                reason: body.Reason,
                actor: actor,
                requestedHours: body.RequestedHours ?? EmergencyWaiverEscalationService.MaxWaiverHours,
                ct: ct).ConfigureAwait(false);

            return Results.Created($"/api/v1/tenants/{tenantId}/waiver-requests/{created.Id}", created);
        })).RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapPost("/tenants/{tenantId}/waiver-requests/{requestId:guid}/approve", (
            string tenantId,
            Guid requestId,
            ApproveEmergencyWaiverRequestDto? body,
            HttpContext http,
            EmergencyWaiverEscalationService escalation,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var approved = await escalation.ApproveAsync(
                tenantId: tenantId,
                requestId: requestId,
                actor: actor,
                durationHours: body?.DurationHours,
                justification: body?.Justification,
                ct: ct).ConfigureAwait(false);
            return Results.Ok(approved);
        })).RequireAuthorization(auth).DisableAntiforgery();

        apiV1.MapPost("/tenants/{tenantId}/waiver-requests/{requestId:guid}/deny", (
            string tenantId,
            Guid requestId,
            DenyEmergencyWaiverRequestDto body,
            HttpContext http,
            EmergencyWaiverEscalationService escalation,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var denied = await escalation.DenyAsync(
                tenantId: tenantId,
                requestId: requestId,
                reason: body.Reason,
                actor: actor,
                ct: ct).ConfigureAwait(false);
            return Results.Ok(denied);
        })).RequireAuthorization(auth).DisableAntiforgery();
    }

    private static async Task<string> ResolveSubjectLabelAsync(
        IGatePassReadStore readStore,
        string tenantId,
        ComplianceCredentialView cred,
        CancellationToken ct)
    {
        if (cred.SubjectScope == RuleSubjectScope.Worker && Guid.TryParse(cred.SubjectId, out var wId))
        {
            var w = await readStore.GetWorkerByIdAsync(tenantId, wId, ct).ConfigureAwait(false);
            if (w is not null)
            {
                return w.FullName;
            }
        }
        else if (cred.SubjectScope == RuleSubjectScope.Equipment && Guid.TryParse(cred.SubjectId, out var eId))
        {
            var e = await readStore.GetEquipmentByIdAsync(tenantId, eId, ct).ConfigureAwait(false);
            if (e is not null)
            {
                return e.Label;
            }
        }

        return cred.SubjectId;
    }
}
