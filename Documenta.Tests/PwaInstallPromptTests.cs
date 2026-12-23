using Bunit;
using Documenta.Web.Components.Shared;
using Documenta.Web.Localization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class PwaInstallPromptTests
{
    private static BunitContext CreateContext(PwaInstallPrompt.InstallClientState state, string route = "gate/scan")
    {
        var ctx = new BunitContext();
        ctx.Services.AddSingleton<IUiLocalizer>(new UiLocalizer());
        ctx.JSInterop.Setup<PwaInstallPrompt.InstallClientState>("documentaInstall.getState").SetResult(state);
        ctx.JSInterop.Setup<string>("documentaInstall.promptInstall").SetResult("accepted");
        ctx.JSInterop.Setup<bool>("documentaInstall.copyCurrentUrl").SetResult(true);
        ctx.JSInterop.SetupVoid("documentaInstall.dismiss", 7);
        ctx.JSInterop.SetupVoid("documentaInstall.applyUpdate");

        var nav = ctx.Services.GetRequiredService<Bunit.TestDoubles.BunitNavigationManager>();
        nav.NavigateTo($"http://localhost/{route}");
        return ctx;
    }

    [Test]
    public void PwaInstallPrompt_Standalone_RendersNothing()
    {
        using var ctx = CreateContext(new PwaInstallPrompt.InstallClientState(IsStandalone: true));
        var cut = ctx.Render<PwaInstallPrompt>();
        Assert.That(cut.Markup.Trim(), Is.Empty);
    }

    [Test]
    public void PwaInstallPrompt_AndroidNative_TriggersPromptInstall()
    {
        using var ctx = CreateContext(new PwaInstallPrompt.InstallClientState(IsAndroid: true, CanPromptNative: true), "gate/scan");
        var cut = ctx.Render<PwaInstallPrompt>();
        Assert.That(cut.Markup, Does.Contain("Install Gate Scanner"));
        cut.Find("button.btn-primary").Click();
        ctx.JSInterop.VerifyInvoke("documentaInstall.promptInstall");
    }

    [Test]
    public void PwaInstallPrompt_IosSafari_OpensTwoStepGuideModal()
    {
        using var ctx = CreateContext(new PwaInstallPrompt.InstallClientState(IsIos: true), "contractor/wallet");
        var cut = ctx.Render<PwaInstallPrompt>();
        Assert.That(cut.Markup, Does.Contain("Save Credential Wallet"));
        cut.Find("button.btn-primary").Click();
        Assert.That(cut.Markup, Does.Contain("Install GatePass on iPhone / iPad"));
        Assert.That(cut.Markup, Does.Contain("Add to Home Screen"));
    }

    [Test]
    public void PwaInstallPrompt_EmbeddedWebView_ShowsCopyLink()
    {
        using var ctx = CreateContext(new PwaInstallPrompt.InstallClientState(IsEmbeddedWebView: true), "invite/abc");
        var cut = ctx.Render<PwaInstallPrompt>();
        Assert.That(cut.Markup, Does.Contain("in-app browser"));
        cut.Find("button.btn-primary").Click();
        ctx.JSInterop.VerifyInvoke("documentaInstall.copyCurrentUrl");
        Assert.That(cut.Markup, Does.Contain("Link Copied"));
    }

    [Test]
    public void PwaInstallPrompt_HasUpdate_ShowsReloadBanner()
    {
        using var ctx = CreateContext(new PwaInstallPrompt.InstallClientState(IsStandalone: true, HasUpdate: true));
        var cut = ctx.Render<PwaInstallPrompt>();
        Assert.That(cut.Markup, Does.Contain("new version of GatePass is ready"));
        cut.Find("button.btn-primary").Click();
        ctx.JSInterop.VerifyInvoke("documentaInstall.applyUpdate");
    }
}
