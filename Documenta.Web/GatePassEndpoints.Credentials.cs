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
    private static void MapCredentialRoutes(RouteGroupBuilder tenants)
    {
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
                req.IssuedAtUtc, req.ExpiresAtUtc, actor, req.BillingPeriod), ct);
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

    }

    private static void MapExpiryAlertRoutes(RouteGroupBuilder tenants)
    {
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
}
