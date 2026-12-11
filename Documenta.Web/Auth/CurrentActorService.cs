using System.Security.Claims;
using Documenta.Domain.Documents;
using Microsoft.AspNetCore.Components.Authorization;

namespace Documenta.Web.Auth;

public interface ICurrentActorService
{
    ActorContext Current { get; }
    bool IsAuthenticated { get; }
    Task<ActorContext> RefreshAsync();
}

public sealed class StaticCurrentActorService(ActorContext actor, bool isAuthenticated = true) : ICurrentActorService
{
    public ActorContext Current { get; } = actor ?? throw new ArgumentNullException(nameof(actor));
    public bool IsAuthenticated { get; } = isAuthenticated;
    public Task<ActorContext> RefreshAsync() => Task.FromResult(Current);
}

public sealed class BlazorCurrentActorService(AuthenticationStateProvider authStateProvider) : ICurrentActorService
{
    private static readonly ActorContext AnonymousViewer = new("anonymous", "Guest Viewer", DocumentRole.Viewer);

    private readonly AuthenticationStateProvider _authStateProvider = authStateProvider;

    public ActorContext Current { get; private set; } = AnonymousViewer;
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
            IsAuthenticated = true;
        }
        else
        {
            Current = AnonymousViewer;
            IsAuthenticated = false;
        }

        return Current;
    }
}
