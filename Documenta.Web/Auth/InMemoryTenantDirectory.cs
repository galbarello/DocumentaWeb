using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Normalization;

namespace Documenta.Web.Auth;

public sealed class InMemoryTenantDirectory : ITenantDirectory
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, ManagedUserAccount> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, UserInvitation> _invitations = [];

    public InMemoryTenantDirectory(AuthOptions? options = null)
    {
        if (options is not null)
        {
            SeedCore(options);
        }
    }

    public Task SeedFromOptionsIfEmptyAsync(AuthOptions options, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_users.Count == 0)
            {
                SeedCore(options);
            }
        }
        return Task.CompletedTask;
    }

    private void SeedCore(AuthOptions options)
    {
        var accounts = options.Users.Count > 0 ? options.Users : AuthOptions.DefaultDemoUsers;
        foreach (var account in accounts)
        {
            var hash = ResolveHash(account);
            var managed = new ManagedUserAccount(
                SlugNormalizer.Normalize(account.Username),
                account.DisplayName,
                hash,
                account.Role,
                account.TenantId?.Trim().ToLowerInvariant(),
                account.ContractorOrgId?.Trim().ToLowerInvariant(),
                account.AssignedSiteId?.Trim().ToLowerInvariant(),
                account.AuthorizedTenantIds.Select(t => SlugNormalizer.Normalize(t)).ToList(),
                account.GatePassRoles.ToList(),
                IsActive: true,
                CreatedAtUtc: DateTimeOffset.UtcNow);
            _users[managed.Username] = managed;
        }
    }

    public Task<IReadOnlyList<ManagedUserAccount>> GetUsersForTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            IReadOnlyList<ManagedUserAccount> list = _users.Values
                .Where(u => string.Equals(u.TenantId, norm, StringComparison.OrdinalIgnoreCase)
                    || u.AuthorizedTenantIds.Contains(norm, StringComparer.OrdinalIgnoreCase))
                .OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<ManagedUserAccount?> FindUserAsync(string username, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return Task.FromResult<ManagedUserAccount?>(null);
        }
        lock (_lock)
        {
            return Task.FromResult(_users.TryGetValue(username.Trim(), out var u) ? u : null);
        }
    }

    public Task UpsertUserAsync(ManagedUserAccount user, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _users[SlugNormalizer.Normalize(user.Username)] = user with { Username = SlugNormalizer.Normalize(user.Username) };
        }
        return Task.CompletedTask;
    }

    public Task<ManagedUserAccount?> SetUserActiveAsync(string tenantId, string username, bool isActive, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            if (!_users.TryGetValue(username.Trim(), out var existing))
            {
                return Task.FromResult<ManagedUserAccount?>(null);
            }

            var inTenant = string.Equals(existing.TenantId, normTenant, StringComparison.OrdinalIgnoreCase)
                || existing.AuthorizedTenantIds.Contains(normTenant, StringComparer.OrdinalIgnoreCase);
            if (!inTenant)
            {
                return Task.FromResult<ManagedUserAccount?>(null);
            }

            var updated = existing with { IsActive = isActive };
            _users[existing.Username] = updated;
            return Task.FromResult<ManagedUserAccount?>(updated);
        }
    }

    public Task CreateInvitationAsync(UserInvitation invitation, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _invitations[invitation.Id] = invitation;
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<UserInvitation>> GetInvitationsForTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            IReadOnlyList<UserInvitation> list = _invitations.Values
                .Where(i => string.Equals(i.TenantId, norm, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.CreatedAtUtc)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<UserInvitation?> FindInvitationByTokenHashAsync(string tokenHash, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(_invitations.Values.FirstOrDefault(i =>
                string.Equals(i.TokenHash, tokenHash, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public Task MarkInvitationRedeemedAsync(Guid invitationId, string redeemedByUsername, DateTimeOffset redeemedAtUtc, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_invitations.TryGetValue(invitationId, out var inv))
            {
                _invitations[invitationId] = inv with
                {
                    RedeemedAtUtc = redeemedAtUtc,
                    RedeemedByUsername = SlugNormalizer.Normalize(redeemedByUsername)
                };
            }
        }
        return Task.CompletedTask;
    }

    public Task<bool> RevokeInvitationAsync(string tenantId, Guid invitationId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        lock (_lock)
        {
            if (_invitations.TryGetValue(invitationId, out var inv)
                && string.Equals(inv.TenantId, norm, StringComparison.OrdinalIgnoreCase))
            {
                _invitations[invitationId] = inv with { IsRevoked = true };
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }
    }

    internal static string ResolveHash(LocalUserAccount account)
    {
        if (Pbkdf2PasswordHasher.IsHashed(account.PasswordHash))
        {
            return account.PasswordHash!;
        }

        if (Pbkdf2PasswordHasher.IsHashed(account.Password))
        {
            return account.Password;
        }

        return string.IsNullOrEmpty(account.Password)
            ? string.Empty
            : Pbkdf2PasswordHasher.HashPassword(account.Password);
    }
}

