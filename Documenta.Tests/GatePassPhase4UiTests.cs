using System.Text.Json;
using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Documenta.Web.Components.Layout;
using Documenta.Web.Components.Pages;
using Documenta.Web.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class GatePassPhase4UiTests
{
    private const string TenantId = GatePassSampleSeeder.DefaultTenantId;

    private static readonly TenantActorContext HostAdminActor = new(
        "alice",
        "Alice Chen",
        TenantId,
        ContractorOrgId: null,
        AssignedSiteId: null,
        AuthorizedTenantIds: [TenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.HostAdmin });

    private static readonly TenantActorContext ReviewerActor = new(
        "bob",
        "Bob Martinez",
        TenantId,
        ContractorOrgId: null,
        AssignedSiteId: null,
        AuthorizedTenantIds: [TenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext AuditorActor = new(
        "carol",
        "Carol Okafor",
        TenantId,
        ContractorOrgId: null,
        AssignedSiteId: null,
        AuthorizedTenantIds: [TenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.Auditor });

    private static readonly TenantActorContext GateNorthActor = new(
        "gate1",
        "Diego Morales (Gate)",
        TenantId,
        ContractorOrgId: null,
        AssignedSiteId: "plant-north",
        AuthorizedTenantIds: [TenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.GateController });

    private static readonly TenantActorContext GateAllSitesActor = new(
        "gate-all",
        "Sitewide Gate Officer",
        TenantId,
        ContractorOrgId: null,
        AssignedSiteId: null,
        AuthorizedTenantIds: [TenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.GateController });

    private static readonly TenantActorContext ContractorAdminActor = new(
        "contractor1",
        "Elena Rojas (Apex)",
        TenantId: null,
        ContractorOrgId: "apex-contractors",
        AssignedSiteId: null,
        AuthorizedTenantIds: [TenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.ContractorAdmin });

    private static readonly TenantActorContext ContractorWorkerActor = new(
        "worker1",
        "Juan Perez (Contractor)",
        TenantId: null,
        ContractorOrgId: "apex-contractors",
        AssignedSiteId: null,
        AuthorizedTenantIds: [TenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.ContractorWorker });

    private static readonly TenantActorContext AnonymousAuditorActor = new(
        "anonymous",
        "Guest Viewer",
        TenantId,
        ContractorOrgId: null,
        AssignedSiteId: null,
        AuthorizedTenantIds: [TenantId],
        Roles: new HashSet<GatePassRole> { GatePassRole.Auditor });

    private sealed class StubJsRuntime(IJSRuntime fallback) : IJSRuntime
    {
        private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

        public List<(string Identifier, object?[]? Args)> Invocations { get; } = [];
        public Dictionary<string, Func<object?[]?, object?>> Handlers { get; } = new(StringComparer.Ordinal);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            Invocations.Add((identifier, args));

            if (Handlers.TryGetValue(identifier, out var handler))
            {
                var raw = handler(args);
                if (raw is null)
                {
                    return ValueTask.FromResult(default(TValue)!);
                }

                if (raw is TValue typed)
                {
                    return ValueTask.FromResult(typed);
                }

                var json = JsonSerializer.Serialize(raw, WebJsonOptions);
                var deserialized = JsonSerializer.Deserialize<TValue>(json, WebJsonOptions);
                return ValueTask.FromResult(deserialized!);
            }

            return fallback.InvokeAsync<TValue>(identifier, cancellationToken, args);
        }
    }

    private sealed record TestHarness(
        BunitContext Context,
        InMemoryBus Bus,
        InMemoryEventStore EventStore,
        InMemoryDocumentReadStore DocumentReadStore,
        InMemoryGatePassReadStore GatePassStore,
        ClearanceEvaluator ClearanceEvaluator,
        InMemoryTenantSigningKeyStore KeyStore,
        GateQrTokenService TokenService,
        GateCheckService GateCheckService,
        GatePassSampleSeeder Seeder,
        StubJsRuntime JsRuntime);

    private static TestHarness CreateHarness(
        TenantActorContext? tenantActor = null,
        bool isAuthenticated = true,
        ActorContext? docActor = null)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        var stubJs = new StubJsRuntime(ctx.JSInterop.JSRuntime);
        ctx.Services.AddSingleton<IJSRuntime>(stubJs);

        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);

        var docReadStore = new InMemoryDocumentReadStore();
        var docProjector = new DocumentReadModelProjector(docReadStore);
        docProjector.RegisterOn(bus);

        var timeTravel = new DocumentTimeTravelService(eventStore);
        var docHandlers = new DocumentCommandHandlers(new Repository<DocumentAggregate>(eventStore), timeTravel);
        docHandlers.RegisterOn(bus);

        var gatePassStore = new InMemoryGatePassReadStore();
        var gatePassProjector = new GatePassReadModelProjector(gatePassStore);
        gatePassProjector.RegisterOn(bus);

        var gatePassHandlers = new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore));
        gatePassHandlers.RegisterOn(bus);

        var gateCheckHandlers = new GateCheckCommandHandlers(
            new Repository<GateCheckAggregate>(eventStore));
        gateCheckHandlers.RegisterOn(bus);

        var clearanceEvaluator = new ClearanceEvaluator(gatePassStore, docReadStore);
        var keyStore = new InMemoryTenantSigningKeyStore();
        var tokenService = new GateQrTokenService(keyStore, gatePassStore, clearanceEvaluator);
        var gateCheckService = new GateCheckService(bus, gatePassStore, clearanceEvaluator, tokenService, eventStore);
        var blobStorage = new InMemoryBlobStorage(new BlobStorageOptions());
        var preVerifyStore = new InMemoryDocumentPreVerificationStore();
        var preVerifier = new LocalHeuristicPreVerifier();
        var aiOptions = new AiPreVerificationOptions();
        var aiConfigStore = new InMemoryTenantAiConfigStore();
        var aiProtector = new AiSecretProtector("test-master-key-at-least-32-bytes-long!"u8.ToArray());
        var aiConfigService = new TenantAiConfigService(aiConfigStore, aiOptions, aiProtector);
        var preVerifyCoordinator = new CredentialPreVerificationCoordinator(gatePassStore, blobStorage, preVerifier, preVerifyStore);
        var seeder = new GatePassSampleSeeder(bus, gatePassStore);

        var resolvedTenantActor = tenantActor ?? HostAdminActor;
        var resolvedDocActor = docActor ?? new ActorContext(
            resolvedTenantActor.ActorId,
            resolvedTenantActor.DisplayName,
            DocumentRole.Editor);
        var actorService = new StaticCurrentActorService(resolvedDocActor, isAuthenticated, resolvedTenantActor);

        ctx.Services.AddSingleton<IBus>(bus);
        ctx.Services.AddSingleton<ISender>(bus);
        ctx.Services.AddSingleton<IPublisher>(bus);
        ctx.Services.AddSingleton<IEventStore>(eventStore);
        ctx.Services.AddSingleton(docReadStore);
        ctx.Services.AddSingleton<IDocumentReadStore>(docReadStore);
        ctx.Services.AddSingleton(timeTravel);
        ctx.Services.AddSingleton(new DocumentDiffService(timeTravel));
        ctx.Services.AddSingleton<IGatePassReadStore>(gatePassStore);
        ctx.Services.AddSingleton(clearanceEvaluator);
        ctx.Services.AddSingleton<ITenantSigningKeyStore>(keyStore);
        ctx.Services.AddSingleton(tokenService);
        ctx.Services.AddSingleton(gateCheckHandlers);
        ctx.Services.AddSingleton(gateCheckService);
        ctx.Services.AddSingleton(new GateQrRenderer());
        ctx.Services.AddSingleton<IBlobStorage>(blobStorage);
        ctx.Services.AddSingleton<IDocumentPreVerificationStore>(preVerifyStore);
        ctx.Services.AddSingleton<ITenantAiConfigStore>(aiConfigStore);
        ctx.Services.AddSingleton(aiOptions);
        ctx.Services.AddSingleton(aiProtector);
        ctx.Services.AddSingleton(aiConfigService);
        ctx.Services.AddSingleton<IDocumentPreVerifier>(preVerifier);
        ctx.Services.AddSingleton(preVerifyCoordinator);
        ctx.Services.AddSingleton(new SampleDataSeeder(bus));
        ctx.Services.AddSingleton(seeder);
        ctx.Services.AddSingleton(new StorageRuntimeInfo("InMemory", false));
        ctx.Services.AddSingleton<ICurrentActorService>(actorService);
        ctx.Services.AddSingleton<IUiLocalizer, UiLocalizer>();
        ctx.Services.AddSingleton(new UserDirectory(new AuthOptions()));

        return new TestHarness(
            ctx,
            bus,
            eventStore,
            docReadStore,
            gatePassStore,
            clearanceEvaluator,
            keyStore,
            tokenService,
            gateCheckService,
            seeder,
            stubJs);
    }

    private static async Task ClearSoloMendezForPlantNorthAsync(TestHarness h)
    {
        var workers = await h.GatePassStore.GetWorkersAsync(TenantId);
        var solo = workers.Single(w => string.Equals(w.ContractorOrgId, "solo-mendez", StringComparison.OrdinalIgnoreCase));
        var now = DateTimeOffset.UtcNow;

        await SubmitAndApproveAsync(
            h, "solo-mendez", RuleSubjectScope.ContractorOrg, "solo-mendez",
            "GEN-LIABILITY-INS", "solo-gl.pdf", now.AddDays(-5), now.AddDays(120), HostAdminActor);
        await SubmitAndApproveAsync(
            h, "solo-mendez", RuleSubjectScope.Worker, solo.Id.ToString(),
            "GOV-ID-CHECK", "solo-id.pdf", now.AddDays(-5), null, HostAdminActor);
        await SubmitAndApproveAsync(
            h, "solo-mendez", RuleSubjectScope.Worker, solo.Id.ToString(),
            "WORK-AT-HEIGHT-INS", "solo-wh.pdf", now.AddDays(-5), now.AddDays(120), HostAdminActor);
        await SubmitAndApproveAsync(
            h, "solo-mendez", RuleSubjectScope.Worker, solo.Id.ToString(),
            "HEIGHT-TRAINING-CERT", "solo-ht.pdf", now.AddDays(-5), now.AddDays(120), HostAdminActor);
    }

    private static async Task<Guid> SubmitAndApproveAsync(
        TestHarness h,
        string contractorOrgId,
        RuleSubjectScope scope,
        string subjectId,
        string ruleCode,
        string fileName,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset? expiresAtUtc,
        TenantActorContext? submitter = null)
    {
        var credId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            credId,
            TenantId,
            contractorOrgId,
            scope,
            subjectId,
            ruleCode,
            $"tenants/{TenantId}/evidence/test/{fileName}",
            new string('1', 64),
            fileName,
            "application/pdf",
            $"POL-{ruleCode}",
            issuedAtUtc,
            expiresAtUtc,
            submitter ?? ContractorAdminActor));

        await h.Bus.SendAsync(new ApproveCredentialCommand(
            credId,
            TenantId,
            expectedVersion: 0,
            expiresAtUtc,
            "Approved for test",
            ReviewerActor));

        return credId;
    }

    // -----------------------------------------------------------------------
    // 1. NavMenu.razor Role-Aware Navigation & Unauthenticated Guard
    // -----------------------------------------------------------------------

    [Test]
    public async Task NavMenu_UnauthenticatedVisitor_HidesAllGatePassRoutes_AndPreservesPublicLinks()
    {
        var h = CreateHarness(
            tenantActor: AnonymousAuditorActor,
            isAuthenticated: false,
            docActor: new ActorContext("anonymous", "Guest Viewer", DocumentRole.Viewer));
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var cut = h.Context.Render<NavMenu>();

        Assert.That(cut.FindAll("a[href='/gate/scan']"), Is.Empty);
        Assert.That(cut.FindAll("a[href='/contractor/wallet']"), Is.Empty);
        Assert.That(cut.FindAll("a[href='/host/profiles']"), Is.Empty);
        Assert.That(cut.FindAll("a[href='/host/contractors']"), Is.Empty);
        Assert.That(cut.FindAll("a[href='/host/reviews']"), Is.Empty);
        Assert.That(cut.FindAll("a[href='/host/gate-logs']"), Is.Empty);

        Assert.That(cut.Markup, Does.Contain("GatePass Hub"));
        Assert.That(cut.FindAll("a[href='host/policies']"), Has.Count.EqualTo(1));
        Assert.That(cut.FindAll("a[href='events']"), Has.Count.EqualTo(1));
        Assert.That(cut.FindAll("a[href='status']"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task NavMenu_RoleBasedVisibility_ShowsOnlyRoleAuthorizedLinks()
    {
        // GateController: sees /gate/scan and /host/gate-logs
        {
            var h = CreateHarness(GateNorthActor);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();
            var cut = h.Context.Render<NavMenu>();

            Assert.That(cut.FindAll("a[href='/gate/scan']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/host/gate-logs']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/contractor/wallet']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/profiles']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/contractors']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/reviews']"), Is.Empty);
        }

        // ContractorWorker & ContractorAdmin: see /contractor/wallet only
        foreach (var actor in new[] { ContractorWorkerActor, ContractorAdminActor })
        {
            var h = CreateHarness(actor);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();
            var cut = h.Context.Render<NavMenu>();

            Assert.That(cut.FindAll("a[href='/contractor/wallet']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/gate/scan']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/profiles']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/contractors']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/reviews']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/gate-logs']"), Is.Empty);
        }

        // HostAdmin: sees /host/profiles, /host/contractors, /host/reviews, /host/gate-logs, /contractor/wallet
        {
            var h = CreateHarness(HostAdminActor);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();
            var cut = h.Context.Render<NavMenu>();

            Assert.That(cut.FindAll("a[href='/host/profiles']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/host/contractors']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/host/reviews']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/host/gate-logs']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/contractor/wallet']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/gate/scan']"), Is.Empty);
        }

        // HostComplianceReviewer: sees /host/reviews (with pending count badge) and /host/gate-logs
        {
            var h = CreateHarness(ReviewerActor);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();
            var cut = h.Context.Render<NavMenu>();

            var reviewsLink = cut.Find("a[href='/host/reviews']");
            Assert.That(reviewsLink.QuerySelector(".nav-count")?.TextContent.Trim(), Is.EqualTo("1"));
            Assert.That(cut.FindAll("a[href='/host/gate-logs']"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll("a[href='/gate/scan']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/contractor/wallet']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/profiles']"), Is.Empty);
            Assert.That(cut.FindAll("a[href='/host/contractors']"), Is.Empty);
        }
    }

    // -----------------------------------------------------------------------
    // 2. /gate/scan (GateScan.razor)
    // -----------------------------------------------------------------------

    [Test]
    public async Task GateScan_NonGateControllerAndUnauthenticated_RendersErrorAndBlocksScanning()
    {
        // ContractorWorker blocked
        {
            var h = CreateHarness(ContractorWorkerActor);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();

            var cut = h.Context.Render<GateScan>();

            var errorAlert = cut.Find(".alert.alert-error");
            Assert.That(errorAlert.TextContent, Does.Contain("Gate Controller authorization required"));
            Assert.That(cut.FindAll("#gate-scan-token-input"), Is.Empty);
            Assert.That(cut.FindAll("#gate-scan-verify-btn"), Is.Empty);
        }

        // Unauthenticated visitor blocked
        {
            var h = CreateHarness(AnonymousAuditorActor, isAuthenticated: false);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();

            var cut = h.Context.Render<GateScan>();

            var errorAlert = cut.Find(".alert.alert-error");
            Assert.That(errorAlert.TextContent, Does.Contain("Gate Controller authorization required"));
            Assert.That(cut.FindAll("#gate-scan-token-input"), Is.Empty);
            Assert.That(cut.FindAll("#gate-scan-verify-btn"), Is.Empty);
        }
    }

    [Test]
    public async Task GateScan_AuthorizedGateController_RendersDeterministicOfflineDomHooks()
    {
        var h = CreateHarness(GateNorthActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var cut = h.Context.Render<GateScan>();

        var gateRoot = cut.Find("[data-gp-offline-controller='gate-scan']");
        Assert.That(gateRoot.GetAttribute("data-gp-tenant-id"), Is.EqualTo(TenantId));
        Assert.That(cut.Find("#gate-site-input").GetAttribute("value"), Is.EqualTo("plant-north"));
        Assert.That(cut.FindAll("#gate-gate-input"), Has.Count.EqualTo(1));
        var entryBtn = cut.Find("#gate-dir-entry");
        Assert.That(entryBtn.ClassList, Does.Contain("btn-primary"));
        Assert.That(entryBtn.ClassList, Does.Contain("active"));
        Assert.That(cut.FindAll("#gate-dir-exit"), Has.Count.EqualTo(1));
        Assert.That(cut.FindAll("#gate-scan-token-input"), Has.Count.EqualTo(1));
        Assert.That(cut.FindAll("#gate-scan-verify-btn"), Has.Count.EqualTo(1));
        Assert.That(cut.FindAll("#gate-sync-now-btn"), Has.Count.EqualTo(1));
        Assert.That(cut.Find("#gate-pending-count").TextContent.Trim(), Is.EqualTo("0"));
        Assert.That(cut.FindAll("#gate-verdict-host"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task GateScan_OnlineValidWorkerScan_EntryAndExit_RendersGrantedCardAndUpdatesMusterAndLogs()
    {
        var h = CreateHarness(GateNorthActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId);
        var juan = workers.Single(w => w.FullName == "Juan Perez");
        var qr = await h.TokenService.IssueWorkerQrTokenAsync(TenantId, juan.Id);

        var cut = h.Context.Render<GateScan>();

        // Entry scan
        cut.Find("#gate-dir-entry").Click();
        cut.Find("#gate-scan-token-input").Input(qr.Token);
        cut.Find("#gate-scan-verify-btn").Click();

        var grantedCard = cut.Find("#gate-verdict-host .verdict-card.verdict-granted");
        Assert.That(grantedCard.TextContent, Does.Contain("GRANTED"));
        Assert.That(grantedCard.TextContent, Does.Contain("Juan Perez"));
        Assert.That(grantedCard.TextContent, Does.Contain("apex-contractors"));
        Assert.That(grantedCard.TextContent, Does.Contain("Entry"));
        Assert.That(cut.Markup, Does.Contain("Total: 1"));
        Assert.That(cut.Markup, Does.Contain("Workers: 1"));
        Assert.That(cut.Markup, Does.Contain("Recent Gate Scans (1)"));

        // Exit scan
        cut.Find("#gate-dir-exit").Click();
        cut.Find("#gate-scan-verify-btn").Click();

        var exitCard = cut.Find("#gate-verdict-host .verdict-card.verdict-granted");
        Assert.That(exitCard.TextContent, Does.Contain("GRANTED"));
        Assert.That(exitCard.TextContent, Does.Contain("Exit"));
        Assert.That(cut.Markup, Does.Contain("Total: 0"));
        Assert.That(cut.Markup, Does.Contain("Workers: 0"));
        Assert.That(cut.Markup, Does.Contain("Recent Gate Scans (2)"));
    }

    [Test]
    public async Task GateScan_OnlineDeniedScans_SoloMendezAtPlantSouth_AndTamperedToken_RenderDeniedRedCards()
    {
        var h = CreateHarness(GateAllSitesActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();
        await ClearSoloMendezForPlantNorthAsync(h);

        var cut = h.Context.Render<GateScan>();

        // 1. Solo Mendez at plant-south (site restriction denial)
        var soloSouthOpt = cut.FindAll("#gate-demo-picker option")
            .Single(o => o.TextContent.Contains("Carlos Mendez @ plant-south", StringComparison.Ordinal));
        cut.Find("#gate-demo-picker").Change(soloSouthOpt.GetAttribute("value")!);
        cut.Find("#gate-scan-verify-btn").Click();

        var deniedCard = cut.Find("#gate-verdict-host .verdict-card.verdict-denied");
        Assert.That(deniedCard.TextContent, Does.Contain("DENIED"));
        Assert.That(deniedCard.TextContent, Does.Contain("Carlos Mendez"));
        Assert.That(deniedCard.TextContent, Does.Contain("plant-south"));
        Assert.That(deniedCard.TextContent, Does.Contain("Deficiencies"));

        // 2. Tampered ES256 signature token
        cut.Find("#gate-demo-picker").Change("tampered-es256");
        cut.Find("#gate-scan-verify-btn").Click();

        var tamperedCard = cut.Find("#gate-verdict-host .verdict-card.verdict-denied");
        Assert.That(tamperedCard.TextContent, Does.Contain("DENIED"));
        Assert.That(tamperedCard.TextContent, Does.Contain("Deficiencies"));
        Assert.That(tamperedCard.TextContent, Does.Contain("signature").IgnoreCase);
    }

    [Test]
    public async Task GateScan_OfflineMode_VerifiesViaJsInteropQueuesScanAndTriggersSyncWhenOnline()
    {
        var h = CreateHarness(GateNorthActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId);
        var juan = workers.Single(w => w.FullName == "Juan Perez");
        var qr = await h.TokenService.IssueWorkerQrTokenAsync(TenantId, juan.Id);

        var pendingInQueue = 0;
        h.JsRuntime.Handlers["documentaGatePass.verifyTokenOffline"] = _ => new
        {
            isGranted = true,
            outcome = "GRANTED",
            subjectScope = 1,
            subjectId = juan.Id.ToString(),
            subjectLabel = "Juan Perez",
            contractorOrgId = "apex-contractors",
            badgeVersion = 1,
            validUntilUnix = DateTimeOffset.UtcNow.AddDays(5).ToUnixTimeSeconds(),
            deficiencies = Array.Empty<object>(),
            errorCode = (string?)null,
            errorMessage = (string?)null
        };
        h.JsRuntime.Handlers["documentaGatePass.queueOfflineScan"] = _ =>
        {
            pendingInQueue++;
            return pendingInQueue;
        };
        h.JsRuntime.Handlers["documentaGatePass.getPendingScanCount"] = _ => pendingInQueue;
        h.JsRuntime.Handlers["documentaGatePass.syncOfflineScans"] = _ =>
        {
            var synced = pendingInQueue;
            pendingInQueue = 0;
            return new
            {
                totalSubmitted = synced,
                syncedCount = synced,
                duplicateCount = 0,
                discrepancyCount = 0
            };
        };

        var cut = h.Context.Render<GateScan>();

        // Switch offline
        await cut.InvokeAsync(() => cut.Instance.OnConnectivityChanged(false));
        Assert.That(cut.Find(".connectivity-pill").TextContent, Does.Contain("Offline Mode"));

        // Perform offline scan
        cut.Find("#gate-scan-token-input").Input(qr.Token);
        cut.Find("#gate-scan-verify-btn").Click();

        var offlineCard = cut.Find("#gate-verdict-host .verdict-card.verdict-granted");
        Assert.That(offlineCard.TextContent, Does.Contain("GRANTED"));
        Assert.That(offlineCard.TextContent, Does.Contain("Juan Perez"));
        Assert.That(offlineCard.TextContent, Does.Contain("Offline Verified (ES256)"));
        Assert.That(cut.Find("#gate-pending-count").TextContent.Trim(), Is.EqualTo("1"));

        // Return online -> auto-triggers syncOfflineScans
        await cut.InvokeAsync(() => cut.Instance.OnConnectivityChanged(true));
        Assert.That(cut.Find(".connectivity-pill").TextContent, Does.Contain("Online"));
        Assert.That(cut.Find("#gate-pending-count").TextContent.Trim(), Is.EqualTo("0"));
        Assert.That(
            h.JsRuntime.Invocations.Count(i => i.Identifier == "documentaGatePass.syncOfflineScans"),
            Is.EqualTo(1));

        // Clicking Sync Now manually while online also invokes syncOfflineScans
        pendingInQueue = 1;
        cut.Find("#gate-sync-now-btn").Click();
        Assert.That(
            h.JsRuntime.Invocations.Count(i => i.Identifier == "documentaGatePass.syncOfflineScans"),
            Is.EqualTo(2));
    }

    [Test]
    public async Task GateScan_OfflineOutOfSiteGuard_RendersErrorWithoutCallingJsVerifyOrQueue_AndSyncButtonNotDisabled()
    {
        var h = CreateHarness(GateNorthActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId);
        var juan = workers.Single(w => w.FullName == "Juan Perez");
        var qr = await h.TokenService.IssueWorkerQrTokenAsync(TenantId, juan.Id);

        var cut = h.Context.Render<GateScan>();

        // Switch offline
        await cut.InvokeAsync(() => cut.Instance.OnConnectivityChanged(false));
        Assert.That(cut.Find(".connectivity-pill").TextContent, Does.Contain("Offline Mode"));

        // #gate-sync-now-btn must remain enabled (not disabled) while offline so JS fallback can handle it
        Assert.That(cut.Find("#gate-sync-now-btn").HasAttribute("disabled"), Is.False);

        // Change site to plant-south (outside gate1's AssignedSiteId = plant-north)
        cut.Find("#gate-site-input").Input("plant-south");
        cut.Find("#gate-scan-token-input").Input(qr.Token);
        cut.Find("#gate-scan-verify-btn").Click();

        var errorAlerts = cut.FindAll(".alert.alert-error");
        Assert.That(
            errorAlerts.Any(a => a.TextContent.Contains("You are not authorized to scan at site 'plant-south'.", StringComparison.Ordinal)),
            Is.True);

        Assert.That(h.JsRuntime.Invocations.Any(i => i.Identifier == "documentaGatePass.verifyTokenOffline"), Is.False);
        Assert.That(h.JsRuntime.Invocations.Any(i => i.Identifier == "documentaGatePass.queueOfflineScan"), Is.False);
    }

    // -----------------------------------------------------------------------
    // 3. /contractor/wallet (ContractorWallet.razor)
    // -----------------------------------------------------------------------

    [Test]
    public async Task ContractorWallet_ClearedWorker_RendersOfflineHooksSvgQrPngChecklistAndEquipmentStickers()
    {
        var h = CreateHarness(ContractorWorkerActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId, "apex-contractors");
        var juan = workers.Single(w => w.FullName == "Juan Perez");

        var cut = h.Context.Render<ContractorWallet>();

        var walletRoot = cut.Find("[data-gp-offline-controller='contractor-wallet']");
        Assert.That(walletRoot.GetAttribute("data-gp-tenant-id"), Is.EqualTo(TenantId));
        Assert.That(walletRoot.GetAttribute("data-gp-subject-id"), Is.EqualTo(juan.Id.ToString()));
        Assert.That(cut.FindAll("#wallet-badge-container"), Has.Count.EqualTo(1));
        Assert.That(cut.FindAll("#wallet-offline-badge-host"), Has.Count.EqualTo(1));
        Assert.That(cut.FindAll("#wallet-evidence-file"), Has.Count.EqualTo(1));

        var badgeContainer = cut.Find("#wallet-badge-container");
        Assert.That(badgeContainer.TextContent, Does.Contain("Juan Perez"));
        Assert.That(badgeContainer.QuerySelectorAll(".qr-svg-wrap svg"), Has.Count.EqualTo(1));
        Assert.That(
            badgeContainer.QuerySelectorAll($"img[src='/api/v1/tenants/{TenantId}/workers/{juan.Id}/qr.png']"),
            Has.Count.EqualTo(1));

        // Compliance checklist expiry countdowns
        Assert.That(cut.Markup, Does.Contain("Expires in "));
        Assert.That(cut.Markup, Does.Contain("Valid (no expiry)"));

        // Equipment printable stickers
        var stickerGrid = cut.Find(".sticker-grid");
        Assert.That(stickerGrid.TextContent, Does.Contain("Automated Ladder #L-42"));
        Assert.That(stickerGrid.QuerySelectorAll(".sticker-card .qr-svg-wrap svg"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ContractorWallet_Checklist_RendersExpiredCountdownWhenCredentialExpired()
    {
        var h = CreateHarness(ContractorWorkerActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId, "apex-contractors");
        var juan = workers.Single(w => w.FullName == "Juan Perez");
        var now = DateTimeOffset.UtcNow;

        // Submit & approve an already-expired renewal for WORK-AT-HEIGHT-INS to verify Expired countdown
        await SubmitAndApproveAsync(
            h,
            "apex-contractors",
            RuleSubjectScope.Worker,
            juan.Id.ToString(),
            "WORK-AT-HEIGHT-INS",
            "juan-expired-ins.pdf",
            now.AddDays(-60),
            now.AddDays(-4));

        var cut = h.Context.Render<ContractorWallet>();

        Assert.That(cut.Markup, Does.Contain("Expired "));
    }

    [Test]
    public async Task ContractorWallet_DeniedWorker_RendersLockedBadgeWithoutQrPng()
    {
        var h = CreateHarness(ContractorAdminActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId, "apex-contractors");
        var maria = workers.Single(w => w.FullName == "Maria Gomez");

        var cut = h.Context.Render<ContractorWallet>();
        cut.Find("#wallet-worker-select").Change(maria.Id.ToString());

        var badgeContainer = cut.Find("#wallet-badge-container");
        Assert.That(badgeContainer.QuerySelector(".verdict-card.verdict-denied"), Is.Not.Null);
        Assert.That(badgeContainer.TextContent, Does.Contain("BADGE LOCKED"));
        Assert.That(badgeContainer.TextContent, Does.Contain("Maria Gomez"));
        Assert.That(badgeContainer.TextContent, Does.Contain("WORK-AT-HEIGHT-INS"));
        Assert.That(badgeContainer.QuerySelectorAll("img[src*='/qr.png']"), Is.Empty);
    }

    [Test]
    public async Task ContractorWallet_EvidenceUpload_EnforcesRoleFilteredScopesAndUsesContractorOrgSlug()
    {
        // 1. ContractorWorker only gets Worker scope
        {
            var h = CreateHarness(ContractorWorkerActor);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();

            var cut = h.Context.Render<ContractorWallet>();
            var scopeValues = cut.FindAll("#wallet-upload-scope option")
                .Select(o => o.GetAttribute("value"))
                .ToList();

            Assert.That(scopeValues, Is.EqualTo(new[] { "Worker" }));
        }

        // 2. ContractorAdmin gets ContractorOrg and submits using org.ContractorOrgId slug (not Guid)
        {
            var h = CreateHarness(ContractorAdminActor);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();

            h.JsRuntime.Handlers["documentaGatePass.uploadEvidence"] = _ => new
            {
                storageKey = $"tenants/{TenantId}/evidence/gl-renewal.pdf",
                sha256Hex = new string('b', 64),
                contentType = "application/pdf",
                sizeBytes = 2048L,
                fileName = "gl-renewal.pdf"
            };

            var cut = h.Context.Render<ContractorWallet>();
            var scopeValues = cut.FindAll("#wallet-upload-scope option")
                .Select(o => o.GetAttribute("value"))
                .ToList();
            Assert.That(scopeValues, Does.Contain("ContractorOrg"));
            Assert.That(scopeValues, Does.Contain("Worker"));
            Assert.That(scopeValues, Does.Contain("Equipment"));

            cut.Find("#wallet-upload-scope").Change("ContractorOrg");
            cut.Find("#wallet-rule-code-input").Change("GEN-LIABILITY-INS");
            cut.Find("#wallet-policy-input").Change("POL-GL-2027");
            cut.Find("#wallet-submit-evidence-btn").Click();

            var alert = cut.Find(".alert.alert-success");
            Assert.That(alert.TextContent, Does.Contain("gl-renewal.pdf"));

            var orgs = await h.GatePassStore.GetContractorOrgsAsync(TenantId);
            var apexOrg = orgs.Single(o => o.ContractorOrgId == "apex-contractors");
            var creds = await h.GatePassStore.GetCredentialsAsync(TenantId, "apex-contractors");
            var submitted = creds.Single(c => c.FileName == "gl-renewal.pdf");

            Assert.That(submitted.SubjectScope, Is.EqualTo(RuleSubjectScope.ContractorOrg));
            Assert.That(submitted.SubjectId, Is.EqualTo("apex-contractors"));
            Assert.That(submitted.SubjectId, Is.Not.EqualTo(apexOrg.Id.ToString()));
        }
    }

    // -----------------------------------------------------------------------
    // 4. /host/profiles (HostProfiles.razor)
    // -----------------------------------------------------------------------

    [Test]
    public async Task HostProfiles_RendersSeededProfiles_CreatesProfile_AddsAndRemovesRule()
    {
        var h = CreateHarness(HostAdminActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var cut = h.Context.Render<HostProfiles>();

        Assert.That(cut.Markup, Does.Contain("base-entry"));
        Assert.That(cut.Markup, Does.Contain("work-at-height"));
        Assert.That(cut.Markup, Does.Contain("automated-ladder"));

        // Create new profile
        cut.Find("#new-profile-code").Change("confined-space");
        cut.Find("#new-profile-name").Change("Confined Space Entry");
        cut.Find("#new-profile-desc").Change("Atmospheric monitoring and rescue plan");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "+ Create Profile").Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("confined-space"));
        Assert.That(cut.Markup, Does.Contain("Confined Space Entry"));

        var profiles = await h.GatePassStore.GetProfilesAsync(TenantId);
        var created = profiles.Single(p => p.Code == "confined-space");

        // Add rule
        cut.Find($"#rule-code-{created.Id}").Change("GAS-TEST-CERT");
        cut.Find($"#rule-name-{created.Id}").Change("Gas Detector Calibration");
        cut.Find($"#rule-scope-{created.Id}").Change("Equipment");
        var addRuleBtn = cut.Find($"#rule-code-{created.Id}").Closest(".panel")!
            .QuerySelectorAll("button")
            .Single(b => b.TextContent.Trim() == "+ Add Rule");
        addRuleBtn.Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("GAS-TEST-CERT"));
        Assert.That(cut.Markup, Does.Contain("Gas Detector Calibration"));

        // Remove rule
        var removeRuleBtn = cut.Find($"#rule-code-{created.Id}").Closest(".panel")!
            .QuerySelectorAll("button")
            .Single(b => b.TextContent.Trim() == "Remove Rule");
        removeRuleBtn.Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Removed rule 'GAS-TEST-CERT'"));
        var createdPanel = cut.Find($"#rule-code-{created.Id}").Closest(".panel")!;
        Assert.That(createdPanel.QuerySelectorAll("table.audit-table"), Is.Empty);
        Assert.That(createdPanel.TextContent, Does.Contain("No rules attached to this profile yet."));
    }

    // -----------------------------------------------------------------------
    // 5. /host/contractors (HostContractors.razor)
    // -----------------------------------------------------------------------

    [Test]
    public async Task HostContractors_OnboardsCompanyAndSolo_SuspendsReinstates_AndEnforcesWaiverLimit()
    {
        var h = CreateHarness(HostAdminActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var cut = h.Context.Render<HostContractors>();

        // 1. Onboard contractor company
        cut.Find("#org-slug").Change("titan-rigging");
        cut.Find("#org-name").Change("Titan Rigging Corp");
        cut.Find("#org-tax").Change("TAX-30-99887766-2");
        cut.Find("#org-sites").Change("plant-north, plant-south");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Register Contractor Company").Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Titan Rigging Corp"));
        Assert.That(cut.Markup, Does.Contain("titan-rigging"));

        // 2. Onboard solo/independent contractor
        cut.FindAll("button[role='tab']")
            .Single(b => b.TextContent.Trim() == "Solo / Independent Contractor")
            .Click();
        cut.Find("#solo-slug").Change("solo-vega");
        cut.Find("#solo-name").Change("Laura Vega (Independent)");
        cut.Find("#solo-tax").Change("TAX-27-44556677-8");
        cut.Find("#solo-doc").Change("ID-44556677");
        cut.Find("#solo-sites").Change("plant-north");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Register Solo Contractor").Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Laura Vega (Independent)"));
        var soloOrgCard = cut.FindAll(".doc-card")
            .Single(c => c.TextContent.Contains("Slug: solo-vega", StringComparison.Ordinal));
        Assert.That(soloOrgCard.QuerySelector(".badge.badge-inreview")?.TextContent.Trim(), Is.EqualTo("Solo"));

        // 3. Suspend and Reinstate contractor org
        var titanCard = cut.FindAll(".doc-card").Single(c => c.TextContent.Contains("titan-rigging", StringComparison.Ordinal));
        titanCard.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Suspend Org").Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Suspended"));
        titanCard = cut.FindAll(".doc-card").Single(c => c.TextContent.Contains("titan-rigging", StringComparison.Ordinal));
        titanCard.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Reinstate Org").Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Active"));

        // 4. Emergency waiver > 72h rejected with invalid-waiver-duration; <= 72h succeeds
        var workers = await h.GatePassStore.GetWorkersAsync(TenantId);
        var maria = workers.Single(w => w.FullName == "Maria Gomez");

        var mariaCard = cut.FindAll(".doc-card").Single(c => c.TextContent.Contains("Maria Gomez", StringComparison.Ordinal));
        mariaCard.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Grant Emergency Waiver").Click();

        cut.Find($"#worker-waiver-rule-{maria.Id}").Change("WORK-AT-HEIGHT-INS");
        cut.Find($"#worker-waiver-hours-{maria.Id}").Change("73");
        cut.Find($"#worker-waiver-just-{maria.Id}").Change("Emergency shutdown maintenance");
        cut.Find($"#worker-waiver-hours-{maria.Id}").Closest(".doc-card")!
            .QuerySelectorAll("button")
            .Single(b => b.TextContent.Trim() == "Submit Worker Waiver")
            .Click();

        var waiverError = cut.FindAll(".alert.alert-error")
            .First(a => a.TextContent.Contains("72 hours", StringComparison.Ordinal));
        Assert.That(waiverError.TextContent, Does.Contain("Temporary waivers must expire between now and 72 hours in the future."));

        cut.Find($"#worker-waiver-hours-{maria.Id}").Change("24");
        cut.Find($"#worker-waiver-hours-{maria.Id}").Closest(".doc-card")!
            .QuerySelectorAll("button")
            .Single(b => b.TextContent.Trim() == "Submit Worker Waiver")
            .Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Granted 24h emergency waiver"));
        Assert.That(cut.Markup, Does.Contain("Active Waivers:"));
    }

    // -----------------------------------------------------------------------
    // 6. /host/reviews (HostReviews.razor)
    // -----------------------------------------------------------------------

    [Test]
    public async Task HostReviews_RendersEvidenceLinks_EnforcesFourEyes_ApprovesRejectsAndRevokes()
    {
        // First render as HostAdmin ("alice") who submitted alice-self-upload.pdf to verify four-eyes self-approval block
        var hAdmin = CreateHarness(HostAdminActor);
        using var _ = hAdmin.Context;
        await hAdmin.Seeder.SeedAsync();

        var workersAdmin = await hAdmin.GatePassStore.GetWorkersAsync(TenantId, "apex-contractors");
        var juanAdmin = workersAdmin.Single(w => w.FullName == "Juan Perez");

        var selfCredId = Guid.NewGuid();
        await hAdmin.Bus.SendAsync(new SubmitCredentialCommand(
            selfCredId,
            TenantId,
            "apex-contractors",
            RuleSubjectScope.Worker,
            juanAdmin.Id.ToString(),
            "GOV-ID-CHECK",
            $"tenants/{TenantId}/evidence/alice-self-upload.pdf",
            new string('c', 64),
            "alice-self-upload.pdf",
            "application/pdf",
            "POL-ALICE-SELF",
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(90),
            HostAdminActor));

        var adminCut = hAdmin.Context.Render<HostReviews>();
        var selfCard = adminCut.FindAll(".panel").Single(p => p.TextContent.Contains("alice-self-upload.pdf", StringComparison.Ordinal));
        Assert.That(selfCard.TextContent, Does.Contain("Self-submitted"));
        selfCard.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Approve").Click();

        Assert.That(
            adminCut.Find(".alert.alert-error").TextContent,
            Does.Contain("submitted this credential and cannot self-approve it"));

        // Now test full Reviewer workflow (Approve, Reject with mandatory reason, Revoke) as Bob (HostComplianceReviewer)
        var h = CreateHarness(ReviewerActor);
        using var __ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId, "apex-contractors");
        var juan = workers.Single(w => w.FullName == "Juan Perez");

        var rejectTargetCredId = Guid.NewGuid();
        await h.Bus.SendAsync(new SubmitCredentialCommand(
            rejectTargetCredId,
            TenantId,
            "apex-contractors",
            RuleSubjectScope.Worker,
            juan.Id.ToString(),
            "HEIGHT-TRAINING-CERT",
            $"tenants/{TenantId}/evidence/blurry-cert.pdf",
            new string('d', 64),
            "blurry-cert.pdf",
            "application/pdf",
            "POL-BLURRY",
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(90),
            ContractorAdminActor));

        var creds = await h.GatePassStore.GetCredentialsAsync(TenantId);
        var mariaPendingCred = creds.Single(c => c.FileName == "maria-height-ins.pdf");

        var cut = h.Context.Render<HostReviews>();

        // Evidence download link present
        Assert.That(
            cut.FindAll($"a[href='/api/v1/tenants/{TenantId}/evidence/{mariaPendingCred.StorageKey}']"),
            Has.Count.EqualTo(1));

        // 1. Approve Maria's pending credential (submitted by contractor1)
        var mariaCard = cut.FindAll(".panel").Single(p => p.TextContent.Contains("maria-height-ins.pdf", StringComparison.Ordinal));
        mariaCard.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Approve").Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Approved WORK-AT-HEIGHT-INS"));

        // 2. Reject requires mandatory reason
        var rejectCard = cut.FindAll(".panel").Single(p => p.TextContent.Contains("blurry-cert.pdf", StringComparison.Ordinal));
        rejectCard.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Reject").Click();

        Assert.That(cut.Find(".alert.alert-error").TextContent, Does.Contain("A rejection reason is mandatory."));

        cut.Find($"#reject-reason-{rejectTargetCredId}").Change("Document scan is unreadable");
        rejectCard = cut.FindAll(".panel").Single(p => p.TextContent.Contains("blurry-cert.pdf", StringComparison.Ordinal));
        rejectCard.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Reject").Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Rejected HEIGHT-TRAINING-CERT"));

        // 3. Revoke an Approved credential
        cut.FindAll("button.pill").Single(b => b.TextContent.Trim().StartsWith("Approved (", StringComparison.Ordinal)).Click();
        cut.Find($"#revoke-reason-{mariaPendingCred.Id}").Change("Insurer cancelled policy");
        var approvedMariaCard = cut.FindAll(".panel").Single(p => p.TextContent.Contains("maria-height-ins.pdf", StringComparison.Ordinal));
        approvedMariaCard.QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Revoke Credential").Click();

        Assert.That(cut.Find(".alert.alert-success").TextContent, Does.Contain("Revoked WORK-AT-HEIGHT-INS"));
        Assert.That(cut.Markup, Does.Contain("Revoked (1)"));
    }

    // -----------------------------------------------------------------------
    // 7. /host/gate-logs (HostGateLogs.razor)
    // -----------------------------------------------------------------------

    [Test]
    public async Task HostGateLogs_UnauthenticatedVisitor_IsBlockedAndDoesNotDisplayLogsOrMuster()
    {
        var h = CreateHarness(AnonymousAuditorActor, isAuthenticated: false);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId);
        var juan = workers.Single(w => w.FullName == "Juan Perez");
        var qr = await h.TokenService.IssueWorkerQrTokenAsync(TenantId, juan.Id);
        await h.GateCheckService.ScanAsync(
            TenantId,
            new GateScanRequest(qr.Token, "plant-north", "gate-n1", GateDirection.Entry),
            GateNorthActor);

        var cut = h.Context.Render<HostGateLogs>();

        Assert.That(cut.Find(".alert.alert-error").TextContent, Does.Contain("Sign in"));
        Assert.That(cut.Markup, Does.Not.Contain("Juan Perez"));
        Assert.That(cut.Markup, Does.Not.Contain("SHA-256 Gate Chain"));
        Assert.That(cut.Markup, Does.Not.Contain("Live On-Site Muster List"));
    }

    [Test]
    public async Task HostGateLogs_AuthorizedReader_DisplaysChainBannerFiltersAndLiveMuster()
    {
        var h = CreateHarness(AuditorActor);
        using var _ = h.Context;
        await h.Seeder.SeedAsync();

        var workers = await h.GatePassStore.GetWorkersAsync(TenantId);
        var juan = workers.Single(w => w.FullName == "Juan Perez");
        var juanQr = await h.TokenService.IssueWorkerQrTokenAsync(TenantId, juan.Id);
        await h.GateCheckService.ScanAsync(
            TenantId,
            new GateScanRequest(juanQr.Token, "plant-north", "gate-n1", GateDirection.Entry),
            GateNorthActor);

        var equipment = await h.GatePassStore.GetEquipmentAsync(TenantId);
        var ladder = equipment.Single(e => e.Label == "Automated Ladder #L-42");
        var ladderQr = await h.TokenService.IssueEquipmentQrTokenAsync(TenantId, ladder.Id);
        await h.GateCheckService.ScanAsync(
            TenantId,
            new GateScanRequest(ladderQr.Token, "plant-north", "gate-n1", GateDirection.Entry),
            GateNorthActor);

        var cut = h.Context.Render<HostGateLogs>();

        var integrityBanner = cut.Find(".alert.alert-success");
        Assert.That(integrityBanner.TextContent, Does.Contain("SHA-256 Gate Chain Verified:"));
        var statusLink = integrityBanner.QuerySelector("a[href='/status']");
        Assert.That(statusLink, Is.Not.Null);
        Assert.That(statusLink!.TextContent, Does.Contain("Verify Full SHA-256 Audit Chain"));

        var stats = cut.FindAll(".stat-card").ToDictionary(
            c => c.QuerySelector(".stat-label")!.TextContent.Trim(),
            c => c.QuerySelector(".stat-value")!.TextContent.Trim());
        Assert.That(stats["Total On-Site"], Is.EqualTo("2"));
        Assert.That(stats["Workers On-Site"], Is.EqualTo("1"));
        Assert.That(stats["Equipment On-Site"], Is.EqualTo("1"));

        // Filter by SubjectScope = Equipment
        cut.Find("#log-scope-filter").Change("Equipment");
        Assert.That(cut.Markup, Does.Contain("Automated Ladder #L-42"));
        Assert.That(cut.Markup, Does.Not.Contain("Juan Perez"));

        // Reset scope filter, filter Direction = Entry + search "Juan"
        cut.Find("#log-scope-filter").Change("");
        cut.Find("#log-dir-filter").Change("Entry");
        cut.Find("#log-search-filter").Input("Juan");
        Assert.That(cut.Markup, Does.Contain("Juan Perez"));
        Assert.That(cut.Markup, Does.Not.Contain("Automated Ladder #L-42"));
    }

    // -----------------------------------------------------------------------
    // 8. PWA Static Asset & CSS Verification
    // -----------------------------------------------------------------------

    [Test]
    public void PwaStaticAssets_And_Css_ContainNoExternalCdnsAndSatisfyOfflineContracts()
    {
        var repoRoot = FindRepoRoot();
        var webRoot = Path.Combine(repoRoot, "Documenta.Web", "wwwroot");

        var manifestPath = Path.Combine(webRoot, "manifest.webmanifest");
        var iconPath = Path.Combine(webRoot, "icons", "gatepass-icon.svg");
        var swPath = Path.Combine(webRoot, "service-worker.js");
        var qrJsPath = Path.Combine(webRoot, "js", "qr-scanner.js");
        var cssPath = Path.Combine(webRoot, "app.css");
        var appRazorPath = Path.Combine(repoRoot, "Documenta.Web", "Components", "App.razor");

        foreach (var path in new[] { manifestPath, iconPath, swPath, qrJsPath, cssPath, appRazorPath })
        {
            Assert.That(File.Exists(path), Is.True, $"Expected file to exist: {path}");
        }

        var manifest = File.ReadAllText(manifestPath);
        var icon = File.ReadAllText(iconPath);
        var sw = File.ReadAllText(swPath);
        var qrJs = string.Join(
            "\n",
            Directory.GetFiles(Path.Combine(webRoot, "js"), "*.js")
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Select(File.ReadAllText));
        var css = File.ReadAllText(cssPath);
        var appRazor = File.ReadAllText(appRazorPath);

        string[] forbiddenCdnTokens =
        [
            "https://cdn",
            "http://cdn",
            "unpkg.com",
            "jsdelivr",
            "cdnjs",
            "fonts.googleapis",
            "fonts.gstatic"
        ];

        foreach (var (name, content) in new[]
        {
            ("manifest.webmanifest", manifest),
            ("gatepass-icon.svg", icon),
            ("service-worker.js", sw),
            ("qr-scanner.js", qrJs),
            ("app.css", css),
            ("App.razor", appRazor)
        })
        {
            foreach (var token in forbiddenCdnTokens)
            {
                Assert.That(
                    content,
                    Does.Not.Contain(token).IgnoreCase,
                    $"{name} must be self-hosted with zero external CDN URLs (found '{token}').");
            }
        }

        // Manifest JSON contract
        using var manifestDoc = JsonDocument.Parse(manifest);
        Assert.That(manifestDoc.RootElement.GetProperty("name").GetString(), Is.EqualTo("Documenta GatePass"));
        Assert.That(manifestDoc.RootElement.GetProperty("display").GetString(), Is.EqualTo("standalone"));
        Assert.That(
            manifestDoc.RootElement.GetProperty("icons")[0].GetProperty("src").GetString(),
            Is.EqualTo("/icons/gatepass-icon.svg"));

        // Service Worker contracts
        Assert.That(sw, Does.Contain("documenta-gatepass-shell-v1"));
        Assert.That(sw, Does.Contain("documenta-gatepass-data-v1"));
        Assert.That(sw, Does.Contain("/.well-known/gate-jwks/"));
        Assert.That(sw, Does.Contain("gate\\/revocations"));
        Assert.That(sw, Does.Contain("/gate/scan"));
        Assert.That(sw, Does.Contain("/contractor/wallet"));

        // QR scanner & Web Crypto ES256 contracts
        Assert.That(qrJs, Does.Contain("crypto.subtle.importKey"));
        Assert.That(qrJs, Does.Contain("crypto.subtle.verify"));
        Assert.That(qrJs, Does.Contain("ECDSA"));
        Assert.That(qrJs, Does.Contain("BarcodeDetector"));
        Assert.That(qrJs, Does.Contain("documenta-gatepass-db"));
        Assert.That(qrJs, Does.Contain("/gate/scans/sync"));
        Assert.That(qrJs, Does.Contain("/.well-known/gate-jwks/"));
        Assert.That(qrJs, Does.Contain("decodeDotNetGuidSub"));
        Assert.That(qrJs, Does.Contain("syncInFlightByTenant"));
        Assert.That(qrJs, Does.Contain("unregisterConnectivity"));

        // CSS tokens & offline/print contracts
        Assert.That(css, Does.Contain("html.gp-offline"));
        Assert.That(css, Does.Contain("[data-theme=\"dark\"]"));
        Assert.That(css, Does.Contain(".verdict-granted"));
        Assert.That(css, Does.Contain(".verdict-denied"));
        Assert.That(css, Does.Contain(".qr-svg-wrap"));
        Assert.That(css, Does.Contain(".sticker-grid"));
        Assert.That(css, Does.Contain(".sticker-card"));
        Assert.That(css, Does.Contain("@media print"));

        // App.razor wiring
        Assert.That(appRazor, Does.Contain("manifest.webmanifest"));
        Assert.That(appRazor, Does.Contain("icons/gatepass-icon.svg"));
        Assert.That(appRazor, Does.Contain("js/qr-scanner.js"));
        Assert.That(appRazor, Does.Contain("navigator.serviceWorker.register('/service-worker.js')"));
    }

    // -----------------------------------------------------------------------
    // 9. Regression: Unauthenticated & Contractor-Role Data-Leakage Guards
    // -----------------------------------------------------------------------

    [Test]
    public async Task HostAdminPages_UnauthenticatedAndContractorRoles_BlockAccessAndDoNotLeakTenantData()
    {
        var blockedActors = new (TenantActorContext Actor, bool IsAuthenticated, string Label)[]
        {
            (AnonymousAuditorActor, false, "Unauthenticated visitor"),
            (ContractorWorkerActor, true, "ContractorWorker"),
            (ContractorAdminActor, true, "ContractorAdmin")
        };

        foreach (var (actor, isAuthenticated, label) in blockedActors)
        {
            var h = CreateHarness(actor, isAuthenticated: isAuthenticated);
            using var _ = h.Context;
            await h.Seeder.SeedAsync();

            // /host/profiles must block and hide profile codes & rules
            var profilesCut = h.Context.Render<HostProfiles>();
            Assert.That(profilesCut.FindAll(".alert.alert-error"), Is.Not.Empty, $"Profiles error missing for {label}");
            Assert.That(profilesCut.Markup, Does.Not.Contain("base-entry"), $"Profiles leaked base-entry to {label}");
            Assert.That(profilesCut.Markup, Does.Not.Contain("work-at-height"), $"Profiles leaked work-at-height to {label}");
            Assert.That(profilesCut.Markup, Does.Not.Contain("GEN-LIABILITY-INS"), $"Profiles leaked rule code to {label}");

            // /host/contractors must block and hide orgs, tax IDs, workers, and waivers
            var contractorsCut = h.Context.Render<HostContractors>();
            Assert.That(contractorsCut.FindAll(".alert.alert-error"), Is.Not.Empty, $"Contractors error missing for {label}");
            Assert.That(contractorsCut.Markup, Does.Not.Contain("Apex Industrial Services LLC"), $"Contractors leaked org name to {label}");
            Assert.That(contractorsCut.Markup, Does.Not.Contain("TAX-30-71122334-9"), $"Contractors leaked TaxId to {label}");
            Assert.That(contractorsCut.Markup, Does.Not.Contain("Juan Perez"), $"Contractors leaked worker name to {label}");
            Assert.That(contractorsCut.Markup, Does.Not.Contain("Maria Gomez"), $"Contractors leaked worker name to {label}");
            Assert.That(contractorsCut.Markup, Does.Not.Contain("Carlos Mendez"), $"Contractors leaked solo name to {label}");

            // /host/reviews must block and hide credential rule codes & evidence download links
            var reviewsCut = h.Context.Render<HostReviews>();
            Assert.That(reviewsCut.FindAll(".alert.alert-error"), Is.Not.Empty, $"Reviews error missing for {label}");
            Assert.That(reviewsCut.Markup, Does.Not.Contain("WORK-AT-HEIGHT-INS"), $"Reviews leaked rule code to {label}");
            Assert.That(reviewsCut.Markup, Does.Not.Contain("maria-height-ins.pdf"), $"Reviews leaked filename to {label}");
            Assert.That(reviewsCut.Markup, Does.Not.Contain("/api/v1/tenants/"), $"Reviews leaked evidence URL to {label}");
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Documenta.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Documenta.slnx from AppContext.BaseDirectory.");
    }
}
