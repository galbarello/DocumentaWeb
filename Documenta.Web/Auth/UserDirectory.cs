using Documenta.Infrastructure.Normalization;
using System.Collections.Concurrent;
using System.Security.Claims;
using Documenta.Domain.Documents;
using Documenta.Domain.Tenancy;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Documenta.Web.Auth;

public sealed record AuthenticatedUser(
    ActorContext Actor,
    TenantActorContext TenantActor);

public sealed class UserDirectory
{
    private readonly IReadOnlyList<LocalUserAccount> _accounts;
    private readonly ITenantDirectory? _tenantDirectory;
    private readonly ConcurrentDictionary<string, string> _derivedHashes = new(StringComparer.OrdinalIgnoreCase);

    public bool DemoSignInEnabled { get; }
    public bool OidcEnabled { get; }

    public UserDirectory(AuthOptions options, ITenantDirectory? tenantDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        DemoSignInEnabled = options.EnableDemoSignIn;
        OidcEnabled = options.Oidc.Enabled && !string.IsNullOrWhiteSpace(options.Oidc.Authority);
        _tenantDirectory = tenantDirectory;
        _accounts = options.Users.Count > 0 ? options.Users : AuthOptions.DefaultDemoUsers;
    }

    public IReadOnlyList<LocalUserAccount> GetDemoAccounts() =>
        DemoSignInEnabled ? _accounts : [];

    public ActorContext? Authenticate(string? username, string? password) =>
        AuthenticateFull(username, password)?.Actor;

    public AuthenticatedUser? AuthenticateFull(string? username, string? password) =>
        AuthenticateFullAsync(username, password).GetAwaiter().GetResult();

    public async Task<AuthenticatedUser?> AuthenticateFullAsync(
        string? username,
        string? password,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            return null;
        }

        if (_tenantDirectory is not null)
        {
            var managed = await _tenantDirectory.FindUserAsync(username, cancellationToken).ConfigureAwait(false);
            if (managed is not null)
            {
                if (!managed.IsActive || string.IsNullOrEmpty(managed.PasswordHash)
                    || !Pbkdf2PasswordHasher.VerifyPassword(managed.PasswordHash, password))
                {
                    return null;
                }

                return ToAuthenticatedUser(managed);
            }
        }

        var match = _accounts.FirstOrDefault(u =>
            string.Equals(u.Username, username.Trim(), StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            return null;
        }

        var storedHash = ResolvePasswordHash(match);
        if (storedHash is null || !Pbkdf2PasswordHasher.VerifyPassword(storedHash, password))
        {
            return null;
        }

        return ToAuthenticatedUser(match);
    }

    public ActorContext? FindDemoActor(string? username) =>
        FindDemoUser(username)?.Actor;

    public AuthenticatedUser? FindDemoUser(string? username)
    {
        if (!DemoSignInEnabled || string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var match = _accounts.FirstOrDefault(u =>
            string.Equals(u.Username, username.Trim(), StringComparison.OrdinalIgnoreCase));

        return match is null ? null : ToAuthenticatedUser(match);
    }

    public AuthenticatedUser? FindByActorId(string? actorId) =>
        FindByActorIdAsync(actorId).GetAwaiter().GetResult();

    public async Task<AuthenticatedUser?> FindByActorIdAsync(
        string? actorId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actorId))
        {
            return null;
        }

        if (_tenantDirectory is not null)
        {
            var managed = await _tenantDirectory.FindUserAsync(actorId, cancellationToken).ConfigureAwait(false);
            if (managed is not null)
            {
                return managed.IsActive ? ToAuthenticatedUser(managed) : null;
            }
        }

        var match = _accounts.FirstOrDefault(u =>
            string.Equals(u.Username, actorId.Trim(), StringComparison.OrdinalIgnoreCase));

        return match is null ? null : ToAuthenticatedUser(match);
    }

    public static List<Claim> BuildClaims(AuthenticatedUser user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Actor.ActorId),
            new(ClaimTypes.Name, user.Actor.DisplayName),
            new(ClaimTypes.Role, user.Actor.Role.ToString())
        };

        if (!string.IsNullOrWhiteSpace(user.TenantActor.TenantId))
        {
            claims.Add(new Claim(DocumentaClaimTypes.TenantId, user.TenantActor.TenantId));
        }

        if (!string.IsNullOrWhiteSpace(user.TenantActor.ContractorOrgId))
        {
            claims.Add(new Claim(DocumentaClaimTypes.ContractorOrgId, user.TenantActor.ContractorOrgId));
        }

        if (!string.IsNullOrWhiteSpace(user.TenantActor.AssignedSiteId))
        {
            claims.Add(new Claim(DocumentaClaimTypes.AssignedSiteId, user.TenantActor.AssignedSiteId));
        }

        foreach (var tenant in user.TenantActor.AuthorizedTenantIds)
        {
            claims.Add(new Claim(DocumentaClaimTypes.AuthorizedTenant, tenant));
        }

        foreach (var role in user.TenantActor.Roles)
        {
            claims.Add(new Claim(DocumentaClaimTypes.GatePassRole, role.ToString()));
        }

        return claims;
    }

    public static ClaimsPrincipal CreatePrincipal(AuthenticatedUser user)
    {
        var identity = new ClaimsIdentity(BuildClaims(user), CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    public static ClaimsPrincipal CreatePrincipal(ActorContext actor)
    {
        Claim[] claims =
        [
            new(ClaimTypes.NameIdentifier, actor.ActorId),
            new(ClaimTypes.Name, actor.DisplayName),
            new(ClaimTypes.Role, actor.Role.ToString())
        ];

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    private string? ResolvePasswordHash(LocalUserAccount account)
    {
        if (Pbkdf2PasswordHasher.IsHashed(account.PasswordHash))
        {
            return account.PasswordHash;
        }

        if (Pbkdf2PasswordHasher.IsHashed(account.Password))
        {
            return account.Password;
        }

        if (string.IsNullOrEmpty(account.Password))
        {
            return null;
        }

        return _derivedHashes.GetOrAdd(
            account.Username,
            _ => Pbkdf2PasswordHasher.HashPassword(account.Password));
    }

    private static AuthenticatedUser ToAuthenticatedUser(LocalUserAccount account)
    {
        var actorId = SlugNormalizer.Normalize(account.Username);
        var actor = new ActorContext(actorId, account.DisplayName, account.Role);
        var roles = new HashSet<GatePassRole>(account.GatePassRoles);
        var tenantActor = new TenantActorContext(
            actorId,
            account.DisplayName,
            account.TenantId,
            account.ContractorOrgId,
            account.AssignedSiteId,
            account.AuthorizedTenantIds.ToList(),
            roles);

        return new AuthenticatedUser(actor, tenantActor);
    }

    public static AuthenticatedUser ToAuthenticatedUser(ManagedUserAccount account)
    {
        var actorId = SlugNormalizer.Normalize(account.Username);
        var actor = new ActorContext(actorId, account.DisplayName, account.Role);
        var roles = new HashSet<GatePassRole>(account.GatePassRoles);
        var tenantActor = new TenantActorContext(
            actorId,
            account.DisplayName,
            account.TenantId,
            account.ContractorOrgId,
            account.AssignedSiteId,
            account.AuthorizedTenantIds.ToList(),
            roles);

        return new AuthenticatedUser(actor, tenantActor);
    }
}
