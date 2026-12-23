using Documenta.Infrastructure.Normalization;
using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Web.Auth;
using Documenta.Web.Exports;
using Documenta.Web.Notifications;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

internal static class CommercialEndpoints
{
    public static void MapCommercialApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var tenants = apiV1.MapGroup("/tenants/{tenantId}")
            .RequireAuthorization(auth);

        // --- Outbound HMAC Webhooks ---
        tenants.MapGet("/webhooks", (
            string tenantId,
            HttpContext http,
            IWebhookStore webhookStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
            var subs = await webhookStore.GetSubscriptionsAsync(tenantId, ct).ConfigureAwait(false);
            var views = subs.Select(s => new WebhookSubscriptionView(
                s.Id, s.TenantId, s.Name, s.TargetUrl, s.Events, s.IsActive, s.CreatedAtUtc)).ToList();
            return Results.Ok(views);
        }));

        tenants.MapPost("/webhooks", (
            string tenantId,
            CreateWebhookRequest req,
            HttpContext http,
            IWebhookStore webhookStore,
            NotificationOptions options,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);

            if (string.IsNullOrWhiteSpace(req.Name))
            {
                throw DomainError.Named("invalid-webhook", "Webhook name is required.");
            }

            CompositeNotificationDispatcher.ValidateTargetUrl(req.TargetUrl, options.AllowLoopbackWebhooks);

            var secret = string.IsNullOrWhiteSpace(req.SigningSecret)
                ? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))
                : req.SigningSecret.Trim();

            if (secret.Length < 16)
            {
                throw DomainError.Named("invalid-webhook-secret", "SigningSecret must be at least 16 characters.");
            }

            var sub = new WebhookSubscription(
                Id: Guid.NewGuid(),
                TenantId: SlugNormalizer.Normalize(tenantId),
                Name: req.Name.Trim(),
                TargetUrl: req.TargetUrl.Trim(),
                SigningSecret: secret,
                Events: req.Events?.Distinct().ToList() ?? [],
                IsActive: true,
                CreatedAtUtc: DateTimeOffset.UtcNow);

            await webhookStore.AddSubscriptionAsync(sub, ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/tenants/{tenantId}/webhooks/{sub.Id}", new
            {
                Subscription = new WebhookSubscriptionView(
                    sub.Id, sub.TenantId, sub.Name, sub.TargetUrl, sub.Events, sub.IsActive, sub.CreatedAtUtc),
                SigningSecret = secret
            });
        })).DisableAntiforgery();

        tenants.MapDelete("/webhooks/{subscriptionId:guid}", (
            string tenantId,
            Guid subscriptionId,
            HttpContext http,
            IWebhookStore webhookStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
            var deleted = await webhookStore.DeleteSubscriptionAsync(tenantId, subscriptionId, ct).ConfigureAwait(false);
            return deleted ? Results.NoContent() : Results.NotFound();
        })).DisableAntiforgery();

        tenants.MapGet("/webhooks/deliveries", (
            string tenantId,
            int? limit,
            HttpContext http,
            IWebhookStore webhookStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
            var list = await webhookStore.GetDeliveriesAsync(tenantId, limit ?? 100, ct).ConfigureAwait(false);
            return Results.Ok(list);
        }));

        // --- Signed Auditor Export Bundles (.zip + manifest.sha256) & CSV Reports ---
        tenants.MapGet("/exports/audit-bundle.zip", (
            string tenantId,
            string? contractorOrgId,
            Guid? workerId,
            Guid? equipmentId,
            HttpContext http,
            AuditExportService exports,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            EnsureAuditorOrHostReviewer(actor, tenantId);
            var bytes = await exports.BuildAuditBundleZipAsync(tenantId, contractorOrgId, workerId, equipmentId, ct).ConfigureAwait(false);
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
            return Results.File(bytes, "application/zip", $"documenta-audit-{tenantId}-{stamp}.zip");
        }));

        tenants.MapGet("/exports/legal-audit-pack.zip", (
            string tenantId,
            string? period,
            HttpContext http,
            AuditExportService exports,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            EnsureAuditorOrHostReviewer(actor, tenantId);
            var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
            if (entitlements is not null)
            {
                await entitlements.EnsureFeatureAsync(tenantId, EntitlementFeature.WebhooksAndLegalAuditPack, ct: ct).ConfigureAwait(false);
            }

            var bytes = await exports.BuildLegalAuditPackZipAsync(tenantId, period, ct).ConfigureAwait(false);
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
            return Results.File(bytes, "application/zip", $"documenta-legal-pack-{tenantId}-{stamp}.zip");
        }));

        tenants.MapGet("/exports/gate-logs.csv", (
            string tenantId,
            string? siteId,
            HttpContext http,
            AuditExportService exports,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            EnsureAuditorOrHostReviewer(actor, tenantId);
            var csv = await exports.BuildGateLogsCsvAsync(tenantId, siteId, ct).ConfigureAwait(false);
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"gate-logs-{tenantId}.csv");
        }));

        tenants.MapGet("/exports/muster.csv", (
            string tenantId,
            string? siteId,
            HttpContext http,
            AuditExportService exports,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            EnsureAuditorOrHostReviewer(actor, tenantId);
            var csv = await exports.BuildMusterCsvAsync(tenantId, siteId, ct).ConfigureAwait(false);
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"onsite-muster-{tenantId}.csv");
        }));

        tenants.MapGet("/exports/compliance-matrix.csv", (
            string tenantId,
            string? contractorOrgId,
            HttpContext http,
            AuditExportService exports,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            EnsureAuditorOrHostReviewer(actor, tenantId);
            var csv = await exports.BuildComplianceMatrixCsvAsync(tenantId, contractorOrgId, ct).ConfigureAwait(false);
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"compliance-matrix-{tenantId}.csv");
        }));
    }

    private static void EnsureAuditorOrHostReviewer(TenantActorContext actor, string tenantId)
    {
        TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
        if (actor.IsPlatformAdmin
            || (string.Equals(actor.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                && (actor.HasRole(GatePassRole.HostAdmin)
                    || actor.HasRole(GatePassRole.HostComplianceReviewer)
                    || actor.HasRole(GatePassRole.Auditor))))
        {
            return;
        }

        throw DomainError.Named(
            "tenant-forbidden",
            "Actor '{0}' is not authorized to export compliance bundles for tenant '{1}'.",
            actor.ActorId,
            tenantId);
    }

    internal sealed record CreateWebhookRequest(
        string Name,
        string TargetUrl,
        IReadOnlyList<NotificationEventType>? Events = null,
        string? SigningSecret = null);
}
