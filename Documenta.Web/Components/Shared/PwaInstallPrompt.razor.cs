using Microsoft.JSInterop;

namespace Documenta.Web.Components.Shared;

public partial class PwaInstallPrompt
{
    public sealed record InstallClientState(
        bool IsStandalone = false,
        bool IsIos = false,
        bool IsAndroid = false,
        bool IsEmbeddedWebView = false,
        bool CanPromptNative = false,
        bool HasUpdate = false,
        bool IsDismissed = false);

    private InstallClientState _state = new();
    private bool _loaded;
    private bool _showIosModal;
    private bool _copied;

    private bool ShouldShowPrompt =>
        _loaded
        && !_state.IsStandalone
        && !_state.IsDismissed
        && (_state.IsEmbeddedWebView || _state.CanPromptNative || _state.IsIos);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        try
        {
            _state = await JS.InvokeAsync<InstallClientState>("documentaInstall.getState") ?? new InstallClientState();
            _loaded = true;
            StateHasChanged();
        }
        catch (JSException)
        {
            _loaded = false;
        }
        catch (InvalidOperationException)
        {
            _loaded = false;
        }
    }

    private string ResolveRoleTitle()
    {
        var path = Nav.ToBaseRelativePath(Nav.Uri).ToLowerInvariant();
        if (path.StartsWith("gate/", StringComparison.Ordinal))
        {
            return L.T("pwaInstall.titleGate");
        }

        if (path.StartsWith("contractor/", StringComparison.Ordinal) || path.StartsWith("invite/", StringComparison.Ordinal))
        {
            return L.T("pwaInstall.titleWallet");
        }

        if (path.StartsWith("host/", StringComparison.Ordinal))
        {
            return L.T("pwaInstall.titleHost");
        }

        return L.T("pwaInstall.titleDefault");
    }

    private string ResolveRoleSubtitle() =>
        _state.IsEmbeddedWebView
            ? L.T("pwaInstall.subWebView")
            : L.T("pwaInstall.subDefault");

    private async Task PromptNativeInstallAsync()
    {
        try
        {
            var outcome = await JS.InvokeAsync<string>("documentaInstall.promptInstall");
            if (string.Equals(outcome, "accepted", StringComparison.OrdinalIgnoreCase))
            {
                _state = _state with { CanPromptNative = false, IsStandalone = true };
            }
        }
        catch (JSException)
        {
        }
    }

    private async Task CopyLinkAsync()
    {
        try
        {
            _copied = await JS.InvokeAsync<bool>("documentaInstall.copyCurrentUrl");
        }
        catch (JSException)
        {
            _copied = false;
        }
    }

    private async Task DismissAsync()
    {
        _state = _state with { IsDismissed = true };
        try
        {
            await JS.InvokeVoidAsync("documentaInstall.dismiss", 7);
        }
        catch (JSException)
        {
        }
    }

    private async Task ApplyUpdateAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("documentaInstall.applyUpdate");
        }
        catch (JSException)
        {
        }
    }
}
