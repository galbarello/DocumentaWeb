using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Domain;
using Documenta.Web.Auth;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class TenantIdentityAndInvitationTests
{
    private const string TenantA = "acme-plant";
    private const string TenantB = "beta-refinery";

    private static readonly TenantActorContext HostAdminA = new(
        "alice", "Alice Chen", TenantA, null, null, [TenantA],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext HostAdminB = new(
        "beta-admin", "Beta Admin", TenantB, null, null, [TenantB],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    [Test]
    public async Task InvitationFlow_CreatesRedeemsAuthenticatesRejectsReplayAndSupportsDeactivation()
    {
        var authOptions = new AuthOptions();
        var tenantDirectory = new InMemoryTenantDirectory(authOptions);
        var invitations = new InvitationService(tenantDirectory);
        var userDirectory = new UserDirectory(authOptions, tenantDirectory);

        // 1. Cross-tenant invite rejected
        var crossEx = Assert.ThrowsAsync<DomainError>(() => invitations.CreateAsync(
            TenantA, "evil@beta.com", "Evil", [GatePassRole.ContractorAdmin], "apex-contractors", null, 72, HostAdminB));
        Assert.That(crossEx!.Name, Is.EqualTo("tenant-forbidden"));

        // 2. HostAdmin creates single-use contractor invite
        var created = await invitations.CreateAsync(
            TenantA, "laura@apex.com", "Laura Silva", [GatePassRole.ContractorAdmin], "apex-contractors", null, 48, HostAdminA);
        Assert.That(created.RawToken, Is.Not.Empty);
        Assert.That(created.InvitePath, Does.StartWith("/invite/"));

        // 3. Preview works by raw token; weak password rejected
        var preview = await invitations.PreviewAsync(created.RawToken);
        Assert.That(preview, Is.Not.Null);
        Assert.That(preview!.IsUsable(DateTimeOffset.UtcNow), Is.True);

        var weakEx = Assert.ThrowsAsync<DomainError>(() =>
            invitations.RedeemAsync(created.RawToken, "laura.apex", "Laura Silva", "short"));
        Assert.That(weakEx!.Name, Is.EqualTo("weak-password"));

        // 4. Valid redemption activates PBKDF2-hashed account bound to apex-contractors
        var account = await invitations.RedeemAsync(created.RawToken, "laura.apex", "Laura Silva", "SecurePass2026!");
        Assert.That(account.ContractorOrgId, Is.EqualTo("apex-contractors"));
        Assert.That(account.AuthorizedTenantIds, Contains.Item(TenantA));

        // 5. Replaying the same single-use invite token fails
        var replayEx = Assert.ThrowsAsync<DomainError>(() =>
            invitations.RedeemAsync(created.RawToken, "laura2", "Laura 2", "SecurePass2026!"));
        Assert.That(replayEx!.Name, Is.EqualTo("invitation-redeemed"));

        // 6. Newly invited contractor can authenticate via UserDirectory
        var authed = userDirectory.AuthenticateFull("laura.apex", "SecurePass2026!");
        Assert.That(authed, Is.Not.Null);
        Assert.That(authed!.TenantActor.ContractorOrgId, Is.EqualTo("apex-contractors"));
        Assert.That(authed.TenantActor.HasRole(GatePassRole.ContractorAdmin), Is.True);

        // 7. Deactivating account immediately blocks login & FindByActorId
        var deactivated = await tenantDirectory.SetUserActiveAsync(TenantA, "laura.apex", isActive: false);
        Assert.That(deactivated!.IsActive, Is.False);
        Assert.That(userDirectory.AuthenticateFull("laura.apex", "SecurePass2026!"), Is.Null);
        Assert.That(userDirectory.FindByActorId("laura.apex"), Is.Null);
    }

    [Test]
    public async Task Invitation_RevocationBlocksRedemption()
    {
        var tenantDirectory = new InMemoryTenantDirectory(new AuthOptions());
        var invitations = new InvitationService(tenantDirectory);

        var created = await invitations.CreateAsync(
            TenantA, "guard@acme.com", "New Guard", [GatePassRole.GateController], null, "plant-north", 24, HostAdminA);

        var revoked = await tenantDirectory.RevokeInvitationAsync(TenantA, created.Invitation.Id);
        Assert.That(revoked, Is.True);

        var ex = Assert.ThrowsAsync<DomainError>(() =>
            invitations.RedeemAsync(created.RawToken, "newguard", "New Guard", "SecurePass2026!"));
        Assert.That(ex!.Name, Is.EqualTo("invitation-revoked"));
    }
}
