using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;

namespace Documenta.Web.Auth;

internal static class IdentityEndpoints
{
    public static void MapIdentityApiV1(this RouteGroupBuilder apiV1, string authSchemes)
    {
        var auth = new AuthorizeAttribute { AuthenticationSchemes = authSchemes };
        var tenants = apiV1.MapGroup("/tenants/{tenantId}")
            .RequireAuthorization(auth);

        tenants.MapGet("/users", (
            string tenantId,
            HttpContext http,
            ITenantDirectory directory,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
            var users = await directory.GetUsersForTenantAsync(tenantId, ct).ConfigureAwait(false);
            var views = users.Select(u => new ManagedUserView(
                u.Username, u.DisplayName, u.Email, u.Role, u.TenantId, u.ContractorOrgId,
                u.AssignedSiteId, u.AuthorizedTenantIds, u.GatePassRoles, u.IsActive, u.CreatedAtUtc)).ToList();
            return Results.Ok(views);
        }));

        tenants.MapPost("/users/{username}/status", (
            string tenantId,
            string username,
            SetUserActiveRequest req,
            HttpContext http,
            ITenantDirectory directory,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
            if (string.Equals(actor.ActorId, username.Trim(), StringComparison.OrdinalIgnoreCase) && !req.IsActive)
            {
                throw DomainError.Named("cannot-deactivate-self", "You cannot deactivate your own active administrator account.");
            }

            var updated = await directory.SetUserActiveAsync(tenantId, username, req.IsActive, ct).ConfigureAwait(false);
            if (updated is null)
            {
                return Results.NotFound(new { Code = "user-not-found", Error = $"User '{username}' not found in tenant '{tenantId}'." });
            }

            return Results.Ok(new ManagedUserView(
                updated.Username, updated.DisplayName, updated.Email, updated.Role, updated.TenantId,
                updated.ContractorOrgId, updated.AssignedSiteId, updated.AuthorizedTenantIds,
                updated.GatePassRoles, updated.IsActive, updated.CreatedAtUtc));
        })).DisableAntiforgery();

        tenants.MapGet("/invitations", (
            string tenantId,
            HttpContext http,
            ITenantDirectory directory,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
            var invites = await directory.GetInvitationsForTenantAsync(tenantId, ct).ConfigureAwait(false);
            return Results.Ok(invites.Select(ToSafeView).ToList());
        }));

        tenants.MapPost("/invitations", (
            string tenantId,
            CreateInvitationRequest req,
            HttpContext http,
            InvitationService invitationService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            var created = await invitationService.CreateAsync(
                tenantId,
                req.Email,
                req.TargetDisplayName,
                req.GatePassRoles ?? [],
                req.ContractorOrgId,
                req.AssignedSiteId,
                req.ExpiresInHours ?? 72,
                actor,
                ct).ConfigureAwait(false);

            return Results.Created($"/api/v1/tenants/{tenantId}/invitations/{created.Invitation.Id}", new
            {
                Invitation = ToSafeView(created.Invitation),
                created.RawToken,
                created.InvitePath
            });
        })).DisableAntiforgery();

        tenants.MapPost("/invitations/{invitationId:guid}/revoke", (
            string tenantId,
            Guid invitationId,
            HttpContext http,
            ITenantDirectory directory,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var actor = http.User.ToTenantActorContext();
            TenantAuthorizationGuard.EnsureHostAdmin(actor, tenantId);
            var ok = await directory.RevokeInvitationAsync(tenantId, invitationId, ct).ConfigureAwait(false);
            return ok ? Results.Ok(new { Revoked = true, InvitationId = invitationId }) : Results.NotFound();
        })).DisableAntiforgery();

        // Anonymous self-service invitation preview & redemption
        apiV1.MapGet("/invitations/{token}", (
            string token,
            InvitationService invitationService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var invite = await invitationService.PreviewAsync(token, ct).ConfigureAwait(false);
            if (invite is null)
            {
                return Results.NotFound(new { Code = "invitation-not-found", Error = "Invitation token is invalid." });
            }

            return Results.Ok(new
            {
                invite.TenantId,
                invite.TargetDisplayName,
                invite.ContractorOrgId,
                invite.AssignedSiteId,
                Roles = invite.GatePassRoles.Select(r => r.ToString()).ToList(),
                invite.ExpiresAtUtc,
                Usable = invite.IsUsable(DateTimeOffset.UtcNow),
                invite.IsRevoked,
                Redeemed = invite.RedeemedAtUtc is not null
            });
        })).AllowAnonymous();

        apiV1.MapPost("/invitations/{token}/redeem", (
            string token,
            RedeemInvitationRequest req,
            InvitationService invitationService,
            CancellationToken ct) => GatePassEndpoints.ExecuteAsync(async () =>
        {
            var user = await invitationService.RedeemAsync(token, req.Username, req.DisplayName, req.Password, ct).ConfigureAwait(false);
            var tenantTarget = user.TenantId ?? (user.AuthorizedTenantIds.Count > 0 ? user.AuthorizedTenantIds[0] : null);
            return Results.Created($"/api/v1/tenants/{tenantTarget}/users/{user.Username}",
                new ManagedUserView(
                    user.Username, user.DisplayName, user.Email, user.Role, user.TenantId,
                    user.ContractorOrgId, user.AssignedSiteId, user.AuthorizedTenantIds,
                    user.GatePassRoles, user.IsActive, user.CreatedAtUtc));
        })).AllowAnonymous().DisableAntiforgery();
    }

    public static void MapOidcChallengeEndpoint(this WebApplication app, AuthOptions authOptions)
    {
        app.MapGet("/auth/oidc-login", (string? returnUrl) =>
        {
            if (!authOptions.Oidc.Enabled || string.IsNullOrWhiteSpace(authOptions.Oidc.Authority))
            {
                return Results.Redirect("/login?error=oidc-disabled");
            }

            var redirectUri = !string.IsNullOrWhiteSpace(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal)
                ? returnUrl
                : "/";

            return Results.Challenge(new AuthenticationProperties { RedirectUri = redirectUri }, ["oidc"]);
        }).AllowAnonymous();
    }

    private static object ToSafeView(UserInvitation inv) => new
    {
        inv.Id,
        inv.TenantId,
        inv.Email,
        inv.TargetDisplayName,
        inv.ContractorOrgId,
        inv.AssignedSiteId,
        Roles = inv.GatePassRoles.Select(r => r.ToString()).ToList(),
        inv.InvitedByActorId,
        inv.CreatedAtUtc,
        inv.ExpiresAtUtc,
        inv.RedeemedAtUtc,
        inv.RedeemedByUsername,
        inv.IsRevoked,
        Usable = inv.IsUsable(DateTimeOffset.UtcNow)
    };

    internal sealed record SetUserActiveRequest(bool IsActive);
    internal sealed record CreateInvitationRequest(
        string Email,
        string TargetDisplayName,
        IReadOnlyList<GatePassRole>? GatePassRoles,
        string? ContractorOrgId = null,
        string? AssignedSiteId = null,
        int? ExpiresInHours = 72);
    internal sealed record RedeemInvitationRequest(string Username, string? DisplayName, string Password);
}
