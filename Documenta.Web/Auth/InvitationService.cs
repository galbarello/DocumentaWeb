using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.Documents;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Web.Auth;

public sealed class InvitationService(ITenantDirectory directory)
{
    public static string HashToken(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken.Trim()));
        return Convert.ToHexStringLower(bytes);
    }

    public async Task<CreatedInvitationResult> CreateAsync(
        string tenantId,
        string email,
        string targetDisplayName,
        IReadOnlyList<GatePassRole> gatePassRoles,
        string? contractorOrgId,
        string? assignedSiteId,
        int expiresInHours,
        TenantActorContext actor,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw DomainError.Named("invalid-tenant-id", "Tenant ID is required.");
        }

        var normTenant = SlugNormalizer.Normalize(tenantId);
        TenantAuthorizationGuard.EnsureHostAdmin(actor, normTenant);

        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
        {
            throw DomainError.Named("invalid-invitation", "A valid email address is required.");
        }

        if (string.IsNullOrWhiteSpace(targetDisplayName))
        {
            throw DomainError.Named("invalid-invitation", "Target display name is required.");
        }

        if (gatePassRoles.Count == 0)
        {
            throw DomainError.Named("invalid-invitation", "At least one GatePass role must be assigned.");
        }

        if (gatePassRoles.Contains(GatePassRole.PlatformAdmin) && !actor.IsPlatformAdmin)
        {
            throw DomainError.Named("tenant-forbidden", "Only a PlatformAdmin can invite another PlatformAdmin.");
        }

        var isContractorRole = gatePassRoles.Any(r => r is GatePassRole.ContractorAdmin or GatePassRole.ContractorWorker);
        if (isContractorRole && string.IsNullOrWhiteSpace(contractorOrgId))
        {
            throw DomainError.Named("invalid-invitation", "Contractor invitations must specify a ContractorOrgId.");
        }

        var clampedHours = Math.Clamp(expiresInHours <= 0 ? 72 : expiresInHours, 1, 720);
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var tokenHash = HashToken(rawToken);
        var now = DateTimeOffset.UtcNow;

        var docRole = gatePassRoles.Contains(GatePassRole.HostAdmin)
            ? DocumentRole.Editor
            : gatePassRoles.Contains(GatePassRole.HostComplianceReviewer)
                ? DocumentRole.Approver
                : gatePassRoles.Contains(GatePassRole.Auditor)
                    ? DocumentRole.Auditor
                    : DocumentRole.Viewer;

        var invitation = new UserInvitation(
            Id: Guid.NewGuid(),
            TenantId: normTenant,
            TokenHash: tokenHash,
            Email: SlugNormalizer.Normalize(email),
            TargetDisplayName: targetDisplayName.Trim(),
            ContractorOrgId: string.IsNullOrWhiteSpace(contractorOrgId) ? null : SlugNormalizer.Normalize(contractorOrgId),
            AssignedSiteId: string.IsNullOrWhiteSpace(assignedSiteId) ? null : SlugNormalizer.Normalize(assignedSiteId),
            GatePassRoles: gatePassRoles.Distinct().ToList(),
            DocumentRole: docRole,
            InvitedByActorId: actor.ActorId,
            CreatedAtUtc: now,
            ExpiresAtUtc: now.AddHours(clampedHours));

        await directory.CreateInvitationAsync(invitation, ct).ConfigureAwait(false);
        return new CreatedInvitationResult(invitation, rawToken, $"/invite/{rawToken}");
    }

    public async Task<UserInvitation?> PreviewAsync(string rawToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return null;
        }
        return await directory.FindInvitationByTokenHashAsync(HashToken(rawToken), ct).ConfigureAwait(false);
    }

    public async Task<ManagedUserAccount> RedeemAsync(
        string rawToken,
        string username,
        string? displayName,
        string password,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            throw DomainError.Named("invalid-invitation", "Invitation token is required.");
        }

        var invite = await directory.FindInvitationByTokenHashAsync(HashToken(rawToken), ct).ConfigureAwait(false)
            ?? throw DomainError.Named("invitation-not-found", "Invitation token is invalid.");

        var now = DateTimeOffset.UtcNow;
        if (invite.IsRevoked)
        {
            throw DomainError.Named("invitation-revoked", "This invitation has been revoked.");
        }
        if (invite.RedeemedAtUtc is not null)
        {
            throw DomainError.Named("invitation-redeemed", "This invitation has already been used.");
        }
        if (invite.ExpiresAtUtc <= now)
        {
            throw DomainError.Named("invitation-expired", "This invitation has expired.");
        }

        var normUser = username?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normUser.Length < 3 || normUser.Length > 48 || !normUser.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            throw DomainError.Named("invalid-username", "Username must be 3–48 alphanumeric characters (., -, _ allowed).");
        }

        if (string.IsNullOrEmpty(password) || password.Length < 8)
        {
            throw DomainError.Named("weak-password", "Password must be at least 8 characters long.");
        }

        var existing = await directory.FindUserAsync(normUser, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            throw DomainError.Named("username-taken", "Username '{0}' is already registered.", normUser);
        }

        var isContractor = !string.IsNullOrWhiteSpace(invite.ContractorOrgId);
        var account = new ManagedUserAccount(
            Username: normUser,
            DisplayName: string.IsNullOrWhiteSpace(displayName) ? invite.TargetDisplayName : displayName.Trim(),
            PasswordHash: Pbkdf2PasswordHasher.HashPassword(password),
            Role: invite.DocumentRole,
            TenantId: isContractor ? null : invite.TenantId,
            ContractorOrgId: invite.ContractorOrgId,
            AssignedSiteId: invite.AssignedSiteId,
            AuthorizedTenantIds: isContractor ? [invite.TenantId] : [invite.TenantId],
            GatePassRoles: invite.GatePassRoles,
            IsActive: true,
            CreatedAtUtc: now,
            Email: invite.Email);

        await directory.UpsertUserAsync(account, ct).ConfigureAwait(false);
        await directory.MarkInvitationRedeemedAsync(invite.Id, normUser, now, ct).ConfigureAwait(false);
        return account;
    }
}
