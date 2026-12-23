using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

public sealed record UpdateTenantPrivacyPolicyRequest(
    bool WhatsAppLinkOnlyForSensitivePii,
    bool BlockAllWhatsAppMedia = false,
    IReadOnlyList<string>? SensitiveRulePatterns = null);

internal static class PrivacyPolicyEndpoints
{
    public static void MapPrivacyPolicyEndpoints(this RouteGroupBuilder apiV1, AuthorizeAttribute auth)
    {
        apiV1.MapGet("/tenants/{tenantId}/privacy-policy", (
            string tenantId,
            HttpContext http,
            ITenantPrivacyPolicyStore store,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            if (!GatePassEndpoints.IsHostWideReader(actor, tenantId))
            {
                return Results.Forbid();
            }

            var policy = await store.GetOrDefaultAsync(tenantId, ct).ConfigureAwait(false);
            return Results.Ok(policy);
        })).RequireAuthorization(auth);

        apiV1.MapPut("/tenants/{tenantId}/privacy-policy", (
            string tenantId,
            UpdateTenantPrivacyPolicyRequest req,
            HttpContext http,
            ITenantPrivacyPolicyStore store,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var normTenant = SlugNormalizer.Normalize(tenantId);
            TenantAuthorizationGuard.EnsureTenantAccess(actor, normTenant);
            if (!actor.CanManageHostTenant(normTenant))
            {
                throw DomainError.Named("forbidden-privacy-policy", "Only HostAdmin or PlatformAdmin may update tenant privacy policy.");
            }

            if (req.WhatsAppLinkOnlyForSensitivePii || req.BlockAllWhatsAppMedia)
            {
                var entitlements = http.RequestServices.GetService<IEntitlementEvaluator>();
                if (entitlements is not null)
                {
                    await entitlements.EnsureFeatureAsync(normTenant, EntitlementFeature.SensitivePiiLinkOnly, ct: ct).ConfigureAwait(false);
                }
            }

            var patterns = req.SensitiveRulePatterns is { Count: > 0 }
                ? req.SensitiveRulePatterns
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p.Trim().ToUpperInvariant())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(32)
                    .ToList()
                : TenantPrivacyPolicy.DefaultSensitiveRulePatterns;

            var updated = new TenantPrivacyPolicy(
                TenantId: normTenant,
                WhatsAppLinkOnlyForSensitivePii: req.WhatsAppLinkOnlyForSensitivePii,
                BlockAllWhatsAppMedia: req.BlockAllWhatsAppMedia,
                SensitiveRulePatterns: patterns,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedByActorId: actor.ActorId);

            await store.UpsertAsync(updated, ct).ConfigureAwait(false);

            var auditRecorder = http.RequestServices.GetService<TenantGovernanceAuditRecorder>();
            if (auditRecorder is not null)
            {
                await auditRecorder.RecordAsync(normTenant, new TenantPrivacyPolicyUpdatedEvent
                {
                    TenantId = normTenant,
                    OccurredAtUtc = updated.UpdatedAtUtc,
                    ActorId = actor.ActorId,
                    ActorDisplayName = actor.DisplayName,
                    WhatsAppLinkOnlyForSensitivePii = updated.WhatsAppLinkOnlyForSensitivePii,
                    BlockAllWhatsAppMedia = updated.BlockAllWhatsAppMedia,
                    SensitiveRulePatterns = updated.SensitiveRulePatterns
                }, ct).ConfigureAwait(false);
            }

            return Results.Ok(updated);
        })).RequireAuthorization(auth).DisableAntiforgery();
    }
}
