using Documenta.Domain.Documents;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Normalization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Documenta.Web.Auth;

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
                SlugNormalizer.Normalize(account.Username),
                account.DisplayName,
                InMemoryTenantDirectory.ResolveHash(account),
                account.Role,
                account.TenantId?.Trim().ToLowerInvariant(),
                account.ContractorOrgId?.Trim().ToLowerInvariant(),
                account.AssignedSiteId?.Trim().ToLowerInvariant(),
                account.AuthorizedTenantIds.Select(t => SlugNormalizer.Normalize(t)).ToList(),
                account.GatePassRoles.ToList(),
                IsActive: true,
                CreatedAtUtc: DateTimeOffset.UtcNow);
            await UpsertUserAsync(managed, ct).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<ManagedUserAccount>> GetUsersForTenantAsync(string tenantId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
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
        var norm = SlugNormalizer.Normalize(username);
        var doc = await _users.Find(x => x.Username == norm).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return doc?.ToModel();
    }

    public async Task UpsertUserAsync(ManagedUserAccount user, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(user.Username);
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
            AuthorizedTenantIds = user.AuthorizedTenantIds.Select(t => SlugNormalizer.Normalize(t)).ToList(),
            GatePassRoles = [.. user.GatePassRoles],
            IsActive = user.IsActive,
            CreatedAtUtc = user.CreatedAtUtc
        };
        await _users.ReplaceOneAsync(x => x.Username == norm, doc, new ReplaceOptions { IsUpsert = true }, ct).ConfigureAwait(false);
    }

    public async Task<ManagedUserAccount?> SetUserActiveAsync(string tenantId, string username, bool isActive, CancellationToken ct = default)
    {
        var normTenant = SlugNormalizer.Normalize(tenantId);
        var normUser = SlugNormalizer.Normalize(username);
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
        var norm = SlugNormalizer.Normalize(tenantId);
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
                .Set(x => x.RedeemedByUsername, SlugNormalizer.Normalize(redeemedByUsername)),
            cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task<bool> RevokeInvitationAsync(string tenantId, Guid invitationId, CancellationToken ct = default)
    {
        var norm = SlugNormalizer.Normalize(tenantId);
        var res = await _invitations.UpdateOneAsync(
            x => x.Id == invitationId && x.TenantId == norm,
            Builders<InviteDoc>.Update.Set(x => x.IsRevoked, true),
            cancellationToken: ct).ConfigureAwait(false);
        return res.MatchedCount > 0;
    }
}

