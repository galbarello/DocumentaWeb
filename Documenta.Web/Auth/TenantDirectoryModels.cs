using Documenta.Domain.Documents;
using Documenta.Domain.Tenancy;

namespace Documenta.Web.Auth;

public sealed record ManagedUserAccount(
    string Username,
    string DisplayName,
    string PasswordHash,
    DocumentRole Role,
    string? TenantId,
    string? ContractorOrgId,
    string? AssignedSiteId,
    IReadOnlyList<string> AuthorizedTenantIds,
    IReadOnlyList<GatePassRole> GatePassRoles,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    string? Email = null);

public sealed record ManagedUserView(
    string Username,
    string DisplayName,
    string? Email,
    DocumentRole Role,
    string? TenantId,
    string? ContractorOrgId,
    string? AssignedSiteId,
    IReadOnlyList<string> AuthorizedTenantIds,
    IReadOnlyList<GatePassRole> GatePassRoles,
    bool IsActive,
    DateTimeOffset CreatedAtUtc);

public sealed record UserInvitation(
    Guid Id,
    string TenantId,
    string TokenHash,
    string Email,
    string TargetDisplayName,
    string? ContractorOrgId,
    string? AssignedSiteId,
    IReadOnlyList<GatePassRole> GatePassRoles,
    DocumentRole DocumentRole,
    string InvitedByActorId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? RedeemedAtUtc = null,
    string? RedeemedByUsername = null,
    bool IsRevoked = false)
{
    public bool IsUsable(DateTimeOffset nowUtc) =>
        !IsRevoked && RedeemedAtUtc is null && ExpiresAtUtc > nowUtc;
}

public sealed record CreatedInvitationResult(
    UserInvitation Invitation,
    string RawToken,
    string InvitePath);

public interface ITenantDirectory
{
    Task SeedFromOptionsIfEmptyAsync(AuthOptions options, CancellationToken ct = default);

    Task<IReadOnlyList<ManagedUserAccount>> GetUsersForTenantAsync(string tenantId, CancellationToken ct = default);
    Task<ManagedUserAccount?> FindUserAsync(string username, CancellationToken ct = default);
    Task UpsertUserAsync(ManagedUserAccount user, CancellationToken ct = default);
    Task<ManagedUserAccount?> SetUserActiveAsync(string tenantId, string username, bool isActive, CancellationToken ct = default);

    Task CreateInvitationAsync(UserInvitation invitation, CancellationToken ct = default);
    Task<IReadOnlyList<UserInvitation>> GetInvitationsForTenantAsync(string tenantId, CancellationToken ct = default);
    Task<UserInvitation?> FindInvitationByTokenHashAsync(string tokenHash, CancellationToken ct = default);
    Task MarkInvitationRedeemedAsync(Guid invitationId, string redeemedByUsername, DateTimeOffset redeemedAtUtc, CancellationToken ct = default);
    Task<bool> RevokeInvitationAsync(string tenantId, Guid invitationId, CancellationToken ct = default);
}

