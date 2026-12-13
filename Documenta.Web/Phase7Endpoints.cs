using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

internal static class Phase7Endpoints
{
    public static void MapPhase7ApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var tenants = apiV1.MapGroup("/tenants/{tenantId}")
            .RequireAuthorization(auth);

        // --- AI Document OCR / Pre-Verification Assistant (Human Four-Eyes Remains Mandatory) ---
        tenants.MapPost("/credentials/{credentialId:guid}/preverify", (
            string tenantId,
            Guid credentialId,
            HttpContext http,
            CredentialPreVerificationCoordinator coordinator,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureComplianceReviewer(actor, tenantId);
            var result = await coordinator.PreVerifyCredentialAsync(tenantId, credentialId, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })).DisableAntiforgery();

        tenants.MapGet("/credentials/{credentialId:guid}/preverify", (
            string tenantId,
            Guid credentialId,
            HttpContext http,
            IDocumentPreVerificationStore preVerificationStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureComplianceReviewer(actor, tenantId);
            var result = await preVerificationStore.GetAsync(tenantId, credentialId, ct).ConfigureAwait(false);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }));

        // --- Host Policy Read-Acknowledgement Gating ---
        tenants.MapPost("/workers/{workerId:guid}/policies/{policyDocumentId:guid}/acknowledge", (
            string tenantId,
            Guid workerId,
            Guid policyDocumentId,
            AcknowledgePolicyRequest? req,
            HttpContext http,
            IGatePassReadStore readStore,
            IDocumentReadStore documentReadStore,
            IBus bus,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var worker = await readStore.GetWorkerByIdAsync(tenantId, workerId, ct).ConfigureAwait(false);
            if (worker is null)
            {
                return Results.NotFound(new { Error = "worker-not-found", Message = $"Worker '{workerId}' was not found." });
            }

            var doc = documentReadStore.GetDocument(policyDocumentId);
            int policyVersion;
            string policyTitle;
            if (doc is not null)
            {
                if (!string.Equals(doc.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
                {
                    throw DomainError.Named("tenant-forbidden", "Policy document does not belong to tenant '{0}'.", tenantId);
                }

                if (doc.Status != DocumentStatus.Published)
                {
                    throw DomainError.Named("policy-not-published", "Only Published Host policies can be acknowledged.");
                }

                policyVersion = doc.Version;
                policyTitle = doc.Title;
            }
            else if (req is not null && !string.IsNullOrWhiteSpace(req.PolicyTitle) && req.PolicyVersion is >= 0)
            {
                policyVersion = req.PolicyVersion.Value;
                policyTitle = req.PolicyTitle.Trim();
            }
            else
            {
                return Results.NotFound(new { Error = "policy-not-found", Message = $"Policy document '{policyDocumentId}' was not found." });
            }

            await bus.SendAsync(new AcknowledgeWorkerPolicyCommand(
                workerId,
                tenantId,
                worker.Version,
                policyDocumentId,
                policyVersion,
                policyTitle,
                actor), ct).ConfigureAwait(false);

            var updated = await readStore.GetWorkerByIdAsync(tenantId, workerId, ct).ConfigureAwait(false);
            return Results.Ok(updated);
        })).DisableAntiforgery();

        // --- Daily Equipment Pre-Use Safety Checklists ---
        tenants.MapPost("/equipment/{equipmentId:guid}/preuse-checks", (
            string tenantId,
            Guid equipmentId,
            RecordPreUseCheckRequest req,
            HttpContext http,
            IGatePassReadStore readStore,
            IBus bus,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var equipment = await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct).ConfigureAwait(false);
            if (equipment is null)
            {
                return Results.NotFound(new { Error = "equipment-not-found", Message = $"Equipment '{equipmentId}' was not found." });
            }

            var checkId = Guid.NewGuid();
            await bus.SendAsync(new RecordEquipmentPreUseCheckCommand(
                checkId,
                equipmentId,
                tenantId,
                equipment.Version,
                req.Items ?? [],
                actor), ct).ConfigureAwait(false);

            var updated = await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct).ConfigureAwait(false);
            var checks = await readStore.GetEquipmentPreUseChecksAsync(tenantId, equipmentId, limit: 1, ct).ConfigureAwait(false);
            var latestCheck = checks.Count > 0 ? checks[0] : null;
            return Results.Created(
                $"/api/v1/tenants/{tenantId}/equipment/{equipmentId}/preuse-checks",
                new { Equipment = updated, Check = latestCheck });
        })).DisableAntiforgery();

        tenants.MapGet("/equipment/{equipmentId:guid}/preuse-checks", (
            string tenantId,
            Guid equipmentId,
            HttpContext http,
            IGatePassReadStore readStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var equipment = await readStore.GetEquipmentByIdAsync(tenantId, equipmentId, ct).ConfigureAwait(false);
            if (equipment is null)
            {
                return Results.NotFound(new { Error = "equipment-not-found", Message = $"Equipment '{equipmentId}' was not found." });
            }

            var allowed = actor.CanManageHostTenant(tenantId)
                || actor.CanAuditTenant(tenantId)
                || actor.CanScanAtGate(tenantId)
                || actor.CanManageContractorOrg(tenantId, equipment.ContractorOrgId)
                || (actor.HasRole(GatePassRole.ContractorWorker)
                    && string.Equals(actor.ContractorOrgId, equipment.ContractorOrgId, StringComparison.OrdinalIgnoreCase)
                    && actor.CanAccessTenant(tenantId));
            if (!allowed)
            {
                throw DomainError.Named("tenant-forbidden", "Actor '{0}' cannot inspect pre-use checklists for equipment '{1}'.", actor.ActorId, equipmentId);
            }

            var checks = await readStore.GetEquipmentPreUseChecksAsync(tenantId, equipmentId, limit: 50, ct).ConfigureAwait(false);
            return Results.Ok(checks);
        }));
    }
}

public sealed record AcknowledgePolicyRequest(string? PolicyTitle = null, int? PolicyVersion = null);
public sealed record RecordPreUseCheckRequest(IReadOnlyList<ChecklistItemAnswer>? Items);
