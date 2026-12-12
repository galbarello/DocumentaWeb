using System.Security.Claims;
using Documenta.Domain.Documents;
using Documenta.Domain.Tenancy;
using Microsoft.AspNetCore.Components.Authorization;

namespace Documenta.Web.Auth;

public interface ICurrentActorService
{
    ActorContext Current { get; }
    TenantActorContext TenantActor { get; }
    bool IsAuthenticated { get; }
    Task<ActorContext> RefreshAsync();
}

public sealed class StaticCurrentActorService(
    ActorContext actor,
    bool isAuthenticated = true,
    TenantActorContext? tenantActor = null) : ICurrentActorService
{
    public ActorContext Current { get; } = actor ?? throw new ArgumentNullException(nameof(actor));
    public TenantActorContext TenantActor { get; } = tenantActor ?? BuildDefaultTenantActor(actor);
    public bool IsAuthenticated { get; } = isAuthenticated;
    public Task<ActorContext> RefreshAsync() => Task.FromResult(Current);

    private static TenantActorContext BuildDefaultTenantActor(ActorContext actor)
    {
        var roles = actor.Role switch
        {
            DocumentRole.Admin => new HashSet<GatePassRole> { GatePassRole.PlatformAdmin, GatePassRole.HostAdmin, GatePassRole.HostComplianceReviewer },
            DocumentRole.Approver => new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer },
            DocumentRole.Editor => new HashSet<GatePassRole> { GatePassRole.HostAdmin },
            _ => new HashSet<GatePassRole> { GatePassRole.Auditor }
        };

        return new TenantActorContext(
            actor.ActorId,
            actor.DisplayName,
            TenantId: "acme-plant",
            ContractorOrgId: null,
            AssignedSiteId: null,
            AuthorizedTenantIds: ["acme-plant"],
            Roles: roles);
    }
}

public sealed class BlazorCurrentActorService(AuthenticationStateProvider authStateProvider) : ICurrentActorService
{
    private static readonly ActorContext AnonymousViewer = new("anonymous", "Guest Viewer", DocumentRole.Viewer);
    private static readonly TenantActorContext AnonymousTenantActor = new(
        "anonymous",
        "Guest Viewer",
        TenantId: "acme-plant",
        ContractorOrgId: null,
        AssignedSiteId: null,
        AuthorizedTenantIds: ["acme-plant"],
        Roles: new HashSet<GatePassRole> { GatePassRole.Auditor });

    private readonly AuthenticationStateProvider _authStateProvider = authStateProvider;

    public ActorContext Current { get; private set; } = AnonymousViewer;
    public TenantActorContext TenantActor { get; private set; } = AnonymousTenantActor;
    public bool IsAuthenticated { get; private set; }

    public async Task<ActorContext> RefreshAsync()
    {
        var state = await _authStateProvider.GetAuthenticationStateAsync().ConfigureAwait(false);
        var user = state.User;

        if (user.Identity?.IsAuthenticated == true)
        {
            var actorId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.Identity.Name ?? "user";
            var displayName = user.FindFirstValue(ClaimTypes.Name) ?? actorId;
            var roleText = user.FindFirstValue(ClaimTypes.Role);
            var role = Enum.TryParse<DocumentRole>(roleText, ignoreCase: true, out var parsed)
                ? parsed
                : DocumentRole.Viewer;

            Current = new ActorContext(actorId, displayName, role);
            TenantActor = user.ToTenantActorContext();
            IsAuthenticated = true;
        }
        else
        {
            Current = AnonymousViewer;
            TenantActor = AnonymousTenantActor;
            IsAuthenticated = false;
        }

        return Current;
    }
}
