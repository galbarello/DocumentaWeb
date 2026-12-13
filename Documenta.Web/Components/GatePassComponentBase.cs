using Documenta.Web.Auth;
using Microsoft.AspNetCore.Components;

namespace Documenta.Web.Components;

/// <summary>
/// Shared Blazor component base providing canonical tenant resolution and safe disposal-aware
/// background event marshaling across all GatePass UI pages.
/// </summary>
public abstract class GatePassComponentBase : ComponentBase, IDisposable
{
    private readonly List<Action> _unsubscribeActions = [];

    [Inject]
    protected ICurrentActorService ActorService { get; set; } = default!;

    protected bool IsDisposed { get; private set; }

    protected string ResolveActiveTenant()
    {
        var actor = ActorService.TenantActor;
        if (!string.IsNullOrWhiteSpace(actor.TenantId))
        {
            return actor.TenantId;
        }

        return actor.AuthorizedTenantIds.Count > 0
            ? actor.AuthorizedTenantIds[0]
            : GatePassSampleSeeder.DefaultTenantId;
    }

    protected void RegisterCleanup(Action unsubscribe)
    {
        ArgumentNullException.ThrowIfNull(unsubscribe);
        _unsubscribeActions.Add(unsubscribe);
    }

    protected void DispatchUiRefresh(Func<Task> refreshAction)
    {
        if (IsDisposed)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            if (IsDisposed)
            {
                return;
            }

            await refreshAction().ConfigureAwait(true);
            if (!IsDisposed)
            {
                StateHasChanged();
            }
        });
    }

    protected void DispatchStateChanged()
    {
        if (IsDisposed)
        {
            return;
        }

        _ = InvokeAsync(() =>
        {
            if (!IsDisposed)
            {
                StateHasChanged();
            }
        });
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        if (disposing)
        {
            foreach (var unsubscribe in _unsubscribeActions)
            {
                unsubscribe();
            }

            _unsubscribeActions.Clear();
        }
    }
}
