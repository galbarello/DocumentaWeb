using System.Security.Cryptography;
using System.Text;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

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
                account.Username.Trim().ToLowerInvariant(),
                account.DisplayName,
                hash,
                account.Role,
                account.TenantId?.Trim().ToLowerInvariant(),
                account.ContractorOrgId?.Trim().ToLowerInvariant(),
                account.AssignedSiteId?.Trim().ToLowerInvariant(),
                account.AuthorizedTenantIds.Select(t => t.Trim().ToLowerInvariant()).ToList(),
                account.GatePassRoles.ToList(),
                IsActive: true,
                CreatedAtUtc: DateTimeOffset.UtcNow);
            _users[managed.Username] = managed;
        }
    }

    public Task<IReadOnlyList<ManagedUserAccount>> GetUsersForTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = tenantId.Trim().ToLowerInvariant();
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
            _users[user.Username.Trim().ToLowerInvariant()] = user with { Username = user.Username.Trim().ToLowerInvariant() };
        }
        return Task.CompletedTask;
    }

    public Task<ManagedUserAccount?> SetUserActiveAsync(string tenantId, string username, bool isActive, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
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
        var norm = tenantId.Trim().ToLowerInvariant();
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
                    RedeemedByUsername = redeemedByUsername.Trim().ToLowerInvariant()
                };
            }
        }
        return Task.CompletedTask;
    }

    public Task<bool> RevokeInvitationAsync(string tenantId, Guid invitationId, CancellationToken ct = default)
    {
        var norm = tenantId.Trim().ToLowerInvariant();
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

public sealed class MongoTenantDirectory(IMongoDatabase database) : ITenantDirectory
{
    private readonly IMongoCollection<UserDoc> _users = database.GetCollection<UserDoc>("gp_users");
    private readonly IMongoCollection<InviteDoc> _invitations = database.GetCollection<InviteDoc>("gp_invitations");

    private sealed class UserDoc
    {
        [BsonId]
        public string Username { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string PasswordHash { get; set; } = string.Empty;
        public DocumentRole Role { get; set; }
        public string? TenantId { get; set; }
        public string? ContractorOrgId { get; set; }
        public string? AssignedSiteId { get; set; }
        public List<string> AuthorizedTenantIds { get; set; } = [];
        public List<GatePassRole> GatePassRoles { get; set; } = [];
        public bool IsActive { get; set; } = true;
        public DateTimeOffset CreatedAtUtc { get; set; }

        public ManagedUserAccount ToModel() =>
            new(Username, DisplayName, PasswordHash, Role, TenantId, ContractorOrgId, AssignedSiteId,
                AuthorizedTenantIds, GatePassRoles, IsActive, CreatedAtUtc, Email);
    }

    private sealed class InviteDoc
    {
        [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
        public Guid Id { get; set; }
        public string TenantId { get; set; } = string.Empty;
        public string TokenHash { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string TargetDisplayName { get; set; } = string.Empty;
        public string? ContractorOrgId { get; set; }
        public string? AssignedSiteId { get; set; }
        public List<GatePassRole> GatePassRoles { get; set; } = [];
        public DocumentRole DocumentRole { get; set; }
        public string InvitedByActorId { get; set; } = string.Empty;
        public DateTimeOffset CreatedAtUtc { get; set; }
        public DateTimeOffset ExpiresAtUtc { get; set; }
        public DateTimeOffset? RedeemedAtUtc { get; set; }
        public string? RedeemedByUsername { get; set; }
        public bool IsRevoked { get; set; }

        public UserInvitation ToModel() =>
            new(Id, TenantId, TokenHash, Email, TargetDisplayName, ContractorOrgId, AssignedSiteId,
                GatePassRoles, DocumentRole, InvitedByActorId, CreatedAtUtc, ExpiresAtUtc,
                RedeemedAtUtc, RedeemedByUsername, IsRevoked);
    }

    public async Task EnsureIndexesAsync(CancellationToken ct = default)
    {
        await _users.Indexes.CreateOneAsync(
            new CreateIndexModel<UserDoc>(
                Builders<UserDoc>.IndexKeys.Ascending(x => x.TenantId),
                new CreateIndexOptions { Name = "ix_gp_users_tenant" }),
            cancellationToken: ct).ConfigureAwait(false);

        await _invitations.Indexes.CreateOneAsync(
            new CreateIndexModel<InviteDoc>(
                Builders<InviteDoc>.IndexKeys.Ascending(x => x.TokenHash),
                new CreateIndexOptions { Name = "ux_gp_invitations_token_hash", Unique = true }),
            cancellationToken: ct).ConfigureAwait(false);

        await _invitations.Indexes.CreateOneAsync(
            new CreateIndexModel<InviteDoc>(
                Builders<InviteDoc>.IndexKeys.Ascending(x => x.TenantId).Descending(x => x.CreatedAtUtc),
                new CreateIndexOptions { Name = "ix_gp_invitations_tenant_created" }),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task SeedFromOptionsIfEmptyAsync(AuthOptions options, CancellationToken ct = default)
    {
        var existingCount = await _users.CountDocumentsAsync(FilterDefinition<UserDoc>.Empty, cancellationToken: ct).ConfigureAwait(false);
        if (existingCount > 0)
        {
            return;
        }

        var accounts = options.Users.Count > 0 ? options.Users : AuthOptions.DefaultDemoUsers;
        foreach (var account in accounts)
        {
            var managed = new ManagedUserAccount(
                account.Username.Trim().ToLowerInvariant(),
                account.DisplayName,
                InMemoryTenantDirectory.ResolveHash(account),
                account.Role,
                account.TenantId?.Trim().ToLowerInvariant(),
                account.ContractorOrgId?.Trim().ToLowerInvariant(),
                account.AssignedSiteId?.Trim().ToLowerInvariant(),
                account.AuthorizedTenantIds.Select(t => t.Trim().ToLowerInvariant()).ToList(),
                account.GatePassRoles.ToList(),
                IsActive: true,
                CreatedAtUtc: DateTimeOffset.UtcNow);
            await UpsertUserAsync(managed, ct).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<ManagedUserAccount>> GetUsersForTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = tenantId.Trim().ToLowerInvariant();
        var filter = Builders<UserDoc>.Filter.Eq(x => x.TenantId, norm)
            | Builders<UserDoc>.Filter.AnyEq(x => x.AuthorizedTenantIds, norm);
        var docs = await _users.Find(filter).SortBy(x => x.Username).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToModel()).ToList();
    }

    public async Task<ManagedUserAccount?> FindUserAsync(string username, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }
        var norm = username.Trim().ToLowerInvariant();
        var doc = await _users.Find(x => x.Username == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToModel();
    }

    public async Task UpsertUserAsync(ManagedUserAccount user, CancellationToken ct = default)
    {
        var norm = user.Username.Trim().ToLowerInvariant();
        var doc = new UserDoc
        {
            Username = norm,
            DisplayName = user.DisplayName,
            Email = user.Email,
            PasswordHash = user.PasswordHash,
            Role = user.Role,
            TenantId = user.TenantId?.Trim().ToLowerInvariant(),
            ContractorOrgId = user.ContractorOrgId?.Trim().ToLowerInvariant(),
            AssignedSiteId = user.AssignedSiteId?.Trim().ToLowerInvariant(),
            AuthorizedTenantIds = user.AuthorizedTenantIds.Select(t => t.Trim().ToLowerInvariant()).ToList(),
            GatePassRoles = [.. user.GatePassRoles],
            IsActive = user.IsActive,
            CreatedAtUtc = user.CreatedAtUtc
        };
        await _users.ReplaceOneAsync(x => x.Username == norm, doc, new ReplaceOptions { IsUpsert = true }, ct).ConfigureAwait(false);
    }

    public async Task<ManagedUserAccount?> SetUserActiveAsync(string tenantId, string username, bool isActive, CancellationToken ct = default)
    {
        var normTenant = tenantId.Trim().ToLowerInvariant();
        var normUser = username.Trim().ToLowerInvariant();
        var filter = Builders<UserDoc>.Filter.Eq(x => x.Username, normUser)
            & (Builders<UserDoc>.Filter.Eq(x => x.TenantId, normTenant)
               | Builders<UserDoc>.Filter.AnyEq(x => x.AuthorizedTenantIds, normTenant));

        var res = await _users.UpdateOneAsync(
            filter,
            Builders<UserDoc>.Update.Set(x => x.IsActive, isActive),
            cancellationToken: ct).ConfigureAwait(false);

        return res.MatchedCount == 0 ? null : await FindUserAsync(normUser, ct).ConfigureAwait(false);
    }

    public async Task CreateInvitationAsync(UserInvitation invitation, CancellationToken ct = default)
    {
        await _invitations.InsertOneAsync(new InviteDoc
        {
            Id = invitation.Id,
            TenantId = invitation.TenantId,
            TokenHash = invitation.TokenHash,
            Email = invitation.Email,
            TargetDisplayName = invitation.TargetDisplayName,
            ContractorOrgId = invitation.ContractorOrgId,
            AssignedSiteId = invitation.AssignedSiteId,
            GatePassRoles = [.. invitation.GatePassRoles],
            DocumentRole = invitation.DocumentRole,
            InvitedByActorId = invitation.InvitedByActorId,
            CreatedAtUtc = invitation.CreatedAtUtc,
            ExpiresAtUtc = invitation.ExpiresAtUtc,
            RedeemedAtUtc = invitation.RedeemedAtUtc,
            RedeemedByUsername = invitation.RedeemedByUsername,
            IsRevoked = invitation.IsRevoked
        }, cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UserInvitation>> GetInvitationsForTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = tenantId.Trim().ToLowerInvariant();
        var docs = await _invitations.Find(x => x.TenantId == norm).SortByDescending(x => x.CreatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return docs.Select(d => d.ToModel()).ToList();
    }

    public async Task<UserInvitation?> FindInvitationByTokenHashAsync(string tokenHash, CancellationToken ct = default)
    {
        var doc = await _invitations.Find(x => x.TokenHash == tokenHash).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToModel();
    }

    public async Task MarkInvitationRedeemedAsync(Guid invitationId, string redeemedByUsername, DateTimeOffset redeemedAtUtc, CancellationToken ct = default)
    {
        await _invitations.UpdateOneAsync(
            x => x.Id == invitationId,
            Builders<InviteDoc>.Update
                .Set(x => x.RedeemedAtUtc, redeemedAtUtc)
                .Set(x => x.RedeemedByUsername, redeemedByUsername.Trim().ToLowerInvariant()),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<bool> RevokeInvitationAsync(string tenantId, Guid invitationId, CancellationToken ct = default)
    {
        var norm = tenantId.Trim().ToLowerInvariant();
        var res = await _invitations.UpdateOneAsync(
            x => x.Id == invitationId && x.TenantId == norm,
            Builders<InviteDoc>.Update.Set(x => x.IsRevoked, true),
            cancellationToken: ct).ConfigureAwait(false);
        return res.MatchedCount > 0;
    }
}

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

        var normTenant = tenantId.Trim().ToLowerInvariant();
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
            Email: email.Trim().ToLowerInvariant(),
            TargetDisplayName: targetDisplayName.Trim(),
            ContractorOrgId: string.IsNullOrWhiteSpace(contractorOrgId) ? null : contractorOrgId.Trim().ToLowerInvariant(),
            AssignedSiteId: string.IsNullOrWhiteSpace(assignedSiteId) ? null : assignedSiteId.Trim().ToLowerInvariant(),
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
