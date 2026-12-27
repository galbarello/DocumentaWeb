using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;
using Documenta.Infrastructure.Storage;
using Documenta.Web.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web;

public sealed record RecordConsentRequest(
    RuleSubjectScope SubjectScope,
    string SubjectId,
    string NoticeVersion,
    string Channel = "web-invite");

public sealed record UpdateRetentionPolicyRequest(
    int DefaultEvidenceRetentionDays,
    int InactiveWorkerAutoShredDays);

public sealed record EraseSubjectPiiRequest(string? Reason = null);

public static class CompliancePostureEndpoints
{
    public static void MapCompliancePostureEndpoints(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var tenants = apiV1.MapGroup("/tenants/{tenantId}/compliance").RequireAuthorization(auth).DisableAntiforgery();

        MapConsentAndRetention(tenants);
        MapErasureAndPosture(tenants);
    }

    private static void MapConsentAndRetention(RouteGroupBuilder tenants)
    {
        tenants.MapPost("/consent", (
            string tenantId,
            RecordConsentRequest req,
            HttpContext http,
            IConsentRecordStore consentStore,
            TenantGovernanceAuditRecorder audit,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            if (string.IsNullOrWhiteSpace(req.SubjectId) || string.IsNullOrWhiteSpace(req.NoticeVersion))
            {
                throw DomainError.Named("invalid-consent-request", "SubjectId and NoticeVersion are required.");
            }

            var normTenant = SlugNormalizer.Normalize(tenantId);
            var now = DateTimeOffset.UtcNow;
            var record = new ConsentRecordView(
                normTenant,
                req.SubjectScope,
                req.SubjectId.Trim(),
                req.NoticeVersion.Trim(),
                string.IsNullOrWhiteSpace(req.Channel) ? "web-invite" : req.Channel.Trim(),
                actor.ActorId,
                now);
            await consentStore.RecordAsync(record, ct).ConfigureAwait(false);
            await audit.RecordAsync(normTenant, new PrivacyConsentRecordedEvent
            {
                TenantId = normTenant,
                SubjectScope = req.SubjectScope,
                SubjectId = record.SubjectId,
                NoticeVersion = record.NoticeVersion,
                Channel = record.Channel,
                ActorId = actor.ActorId,
                OccurredAtUtc = now
            }, ct).ConfigureAwait(false);

            return Results.Ok(record);
        }));

        tenants.MapGet("/consent", (
            string tenantId,
            HttpContext http,
            IConsentRecordStore consentStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            EnsureHostComplianceReader(actor, tenantId);
            return Results.Ok(await consentStore.ListByTenantAsync(tenantId, ct).ConfigureAwait(false));
        }));

        tenants.MapGet("/retention-policy", (
            string tenantId,
            HttpContext http,
            ITenantRetentionPolicyStore retentionStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            return Results.Ok(await retentionStore.GetAsync(tenantId, ct).ConfigureAwait(false));
        }));

        tenants.MapPut("/retention-policy", (
            string tenantId,
            UpdateRetentionPolicyRequest req,
            HttpContext http,
            ITenantRetentionPolicyStore retentionStore,
            TenantGovernanceAuditRecorder audit,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            EnsureHostAdmin(actor, tenantId);

            var normTenant = SlugNormalizer.Normalize(tenantId);
            var now = DateTimeOffset.UtcNow;
            var policy = new TenantRetentionPolicy(
                normTenant,
                Math.Clamp(req.DefaultEvidenceRetentionDays, 30, 36500),
                Math.Clamp(req.InactiveWorkerAutoShredDays, 30, 36500),
                now,
                actor.ActorId);
            await retentionStore.UpsertAsync(policy, ct).ConfigureAwait(false);
            await audit.RecordAsync(normTenant, new TenantRetentionPolicyUpdatedEvent
            {
                TenantId = normTenant,
                DefaultEvidenceRetentionDays = policy.DefaultEvidenceRetentionDays,
                InactiveWorkerAutoShredDays = policy.InactiveWorkerAutoShredDays,
                ActorId = actor.ActorId,
                OccurredAtUtc = now
            }, ct).ConfigureAwait(false);

            return Results.Ok(policy);
        }));
    }

    private static void MapErasureAndPosture(RouteGroupBuilder tenants)
    {
        tenants.MapPost("/subjects/{subjectId}/erase", (
            string tenantId,
            string subjectId,
            EraseSubjectPiiRequest? req,
            HttpContext http,
            ISubjectPiiKeyStore keyStore,
            TenantGovernanceAuditRecorder audit,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            EnsureHostAdmin(actor, tenantId);

            var normTenant = SlugNormalizer.Normalize(tenantId);
            var shredded = await keyStore.DeleteKeyAsync(normTenant, subjectId, ct).ConfigureAwait(false);
            var reason = string.IsNullOrWhiteSpace(req?.Reason) ? "arco-lgpd-erasure" : req!.Reason.Trim();
            await audit.RecordAsync(normTenant, new SubjectPiiErasedEvent
            {
                TenantId = normTenant,
                SubjectId = subjectId.Trim(),
                Reason = reason,
                ActorId = actor.ActorId,
                OccurredAtUtc = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                tenantId = normTenant,
                subjectId = subjectId.Trim(),
                keyShredded = shredded,
                status = SubjectPiiCrypto.RedactedMarker
            });
        }));

        tenants.MapGet("/posture", (
            string tenantId,
            HttpContext http,
            IEventStore eventStore,
            IMalwareScanner malwareScanner,
            ITenantPrivacyPolicyStore privacyStore,
            IConsentRecordStore consentStore,
            ITenantRetentionPolicyStore retentionStore,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureTenantAccess(actor, tenantId);
            EnsureHostComplianceReader(actor, tenantId);

            var integrity = await eventStore.VerifyIntegrityAsync(allowLegacyUnhashed: false, cancellationToken: ct).ConfigureAwait(false);
            var privacy = await privacyStore.GetOrDefaultAsync(tenantId, ct).ConfigureAwait(false);
            var consents = await consentStore.ListByTenantAsync(tenantId, ct).ConfigureAwait(false);
            var retention = await retentionStore.GetAsync(tenantId, ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                tenantId = SlugNormalizer.Normalize(tenantId),
                eventChainValid = integrity.IsValid,
                totalEventsChecked = integrity.TotalEventsChecked,
                clamAvActive = malwareScanner is not NoOpMalwareScanner,
                whatsAppLinkOnlyForSensitivePii = privacy.WhatsAppLinkOnlyForSensitivePii,
                consentRecordsCount = consents.Count,
                evidenceRetentionDays = retention.DefaultEvidenceRetentionDays,
                inactiveWorkerAutoShredDays = retention.InactiveWorkerAutoShredDays,
                evaluatedAtUtc = DateTimeOffset.UtcNow
            });
        }));
    }

    private static void EnsureHostAdmin(TenantActorContext actor, string tenantId)
    {
        if (!actor.CanManageHostTenant(tenantId))
        {
            throw DomainError.Named("forbidden-compliance-admin", "Only HostAdmin or PlatformAdmin may manage retention or PII erasure.");
        }
    }

    private static void EnsureHostComplianceReader(TenantActorContext actor, string tenantId)
    {
        if (!actor.CanAuditTenant(tenantId) && !actor.CanManageHostTenant(tenantId))
        {
            throw DomainError.Named("forbidden-compliance-admin", "Only HostAdmin, Auditor, or PlatformAdmin may inspect compliance posture.");
        }
    }
}
