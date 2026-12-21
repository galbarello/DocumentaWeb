using System.Text;
using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Documenta.Web.Components.Pages;
using Documenta.Web.Localization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class WhatsAppEmergencyWaiverTests
{
    private const string TenantId = "acme-plant";
    private const string OrgId = "apex-waiver";
    private const string HostCuit = "20-30123456-3";

    private static readonly TenantActorContext HostAdmin = new(
        "alice", "Alice Chen", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostAdmin, GatePassRole.HostComplianceReviewer });

    private static readonly TenantActorContext ReviewerOnly = new(
        "bob", "Bob Reviewer", TenantId, null, null, [TenantId],
        new HashSet<GatePassRole> { GatePassRole.HostComplianceReviewer });

    [Test]
    public async Task BorderlineOcrRejection_Offers1TapInteractiveWaiverButton_AndCreatesAuditedPendingRequest()
    {
        var h = await BuildHarnessAsync();
        var link = new WhatsAppContactLink("5491199887766", TenantId, OrgId, "es");
        await h.Contacts.LinkAsync(link.Phone, TenantId, OrgId, link.Locale);

        // Missing No Repetición clause triggers statutory mismatch -> should offer 1-tap 72h emergency waiver
        var blurryBytes = Encoding.UTF8.GetBytes("%PDF-1.4\nPoliza ART basica sin clausula especial");
        h.MediaSource.Add("med-blurry", MediaFetchResult.Ok(blurryBytes, "application/pdf"));

        // Step 1: inbound document -> rule menu
        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("w1", link.Phone, "document", null, "med-blurry", "application/pdf", "art.pdf"));
        var session = await h.Sessions.GetAsync(link.Phone);
        Assert.That(session, Is.Not.Null);
        var norepIdx = session!.RuleOptions.Select((r, i) => (r, i)).First(x => x.r.RuleCode == "AR-ART-NOREP").i + 1;

        // Step 2: pick AR-ART-NOREP -> asks expiry
        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("w2", link.Phone, "text", norepIdx.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        // Step 3: send expiry -> submits, pre-check flags mismatch -> sends 1-tap interactive buttons!
        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("w3", link.Phone, "text", "31/12/2028"));

        var afterSubmit = await h.Sessions.GetAsync(link.Phone);
        Assert.That(afterSubmit, Is.Not.Null);
        Assert.That(afterSubmit!.Step, Is.EqualTo(WhatsAppSessionStep.AwaitingWaiverEscalation));
        Assert.That(afterSubmit.SubmittedCredentialId, Is.Not.Null);
        Assert.That(h.Sender.InteractiveMessages, Has.Count.EqualTo(1));
        Assert.That(h.Sender.InteractiveMessages[0].Buttons.Select(b => b.Id),
            Is.EquivalentTo(new[] { WhatsAppPrompts.WaiverRequestButtonId, WhatsAppPrompts.WaiverSkipButtonId }));

        // Step 4: simulate real Meta Cloud interactive button_reply webhook payload!
        var buttonWebhookJson = $$"""
        {
          "object": "whatsapp_business_account",
          "entry": [{
            "changes": [{
              "value": {
                "messages": [{
                  "id": "w4-btn",
                  "from": "{{link.Phone}}",
                  "type": "interactive",
                  "interactive": {
                    "type": "button_reply",
                    "button_reply": { "id": "waiver:72h", "title": "Pedir excepción 72h" }
                  }
                }]
              }
            }]
          }]
        }
        """;
        var parsed = LatamL2Endpoints.ParseMessages(Encoding.UTF8.GetBytes(buttonWebhookJson));
        Assert.That(parsed, Has.Count.EqualTo(1));
        Assert.That(parsed[0].Text, Is.EqualTo("waiver:72h"));

        await h.Ingest.HandleAsync(parsed[0]);

        Assert.That(await h.Sessions.GetAsync(link.Phone), Is.Null);
        var pending = await h.WaiverStore.GetByTenantAsync(TenantId, EmergencyWaiverRequestStatus.Pending);
        Assert.That(pending, Has.Count.EqualTo(1));
        Assert.That(pending[0].RuleCode, Is.EqualTo("AR-ART-NOREP"));
        Assert.That(pending[0].RequestedHours, Is.EqualTo(72));
        Assert.That(pending[0].RequestedByPhone, Is.EqualTo(link.Phone));
        Assert.That(pending[0].PreCheckMismatches, Is.Not.Empty);
        Assert.That(h.Notifications.Dispatched.Any(n => n.EventType == NotificationEventType.EmergencyWaiverRequested), Is.True);
        Assert.That(h.Sender.TextMessages.Last().Text, Does.Contain("72h"));
    }

    [Test]
    public async Task CleanSubmission_DoesNotOfferWaiverEscalation()
    {
        var h = await BuildHarnessAsync();
        var link = new WhatsAppContactLink("5491112345678", TenantId, OrgId, "es");
        await h.Contacts.LinkAsync(link.Phone, TenantId, OrgId, link.Locale);

        var f931Bytes = Encoding.UTF8.GetBytes($"%PDF-1.4\nFormulario 931 ARCA. Periodo: 03/2026 CUIT {HostCuit}");
        h.MediaSource.Add("med-clean", MediaFetchResult.Ok(f931Bytes, "application/pdf"));

        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("c1", link.Phone, "document", null, "med-clean", "application/pdf", "f931.pdf"));
        await h.Ingest.HandleAsync(new InboundWhatsAppMessage("c2", link.Phone, "text", "1"));

        Assert.That(await h.Sessions.GetAsync(link.Phone), Is.Null);
        Assert.That(h.Sender.InteractiveMessages, Is.Empty);
        Assert.That(h.Sender.TextMessages.Last().Text, Does.Contain("sin observaciones"));
    }

    [Test]
    public async Task HostAdminApproval_Grants72hWaiver_UnblocksClearance_AndNotifiesWhatsApp_WhileNonAdminIsForbidden()
    {
        var h = await BuildHarnessAsync();
        var phone = "5491155443322";
        var workerActor = new TenantActorContext(
            "whatsapp:abc", "WhatsApp +54…3322", null, OrgId, null, [TenantId],
            new HashSet<GatePassRole> { GatePassRole.ContractorWorker });

        // Create a worker-scoped pending emergency waiver request
        var req = await h.Escalation.RequestAsync(
            tenantId: TenantId,
            contractorOrgId: OrgId,
            credentialId: Guid.NewGuid(),
            subjectScope: RuleSubjectScope.Worker,
            subjectId: h.WorkerId.ToString(),
            subjectLabel: "Juan Perez",
            ruleCode: "AR-ART-NOREP",
            ruleDisplayName: "ART No Repeticion",
            preCheckMismatches: ["no-repetition-clause-missing"],
            reason: null,
            actor: workerActor,
            requestedHours: 72,
            requestedByPhone: phone,
            requestedLocale: "es");

        // Idempotency: duplicate escalation for same credential returns same request
        var dup = await h.Escalation.RequestAsync(
            TenantId, OrgId, req.CredentialId, RuleSubjectScope.Worker, h.WorkerId.ToString(),
            "Juan Perez", "AR-ART-NOREP", "ART No Repeticion", ["no-repetition-clause-missing"],
            null, workerActor, 72, phone, "es");
        Assert.That(dup.Id, Is.EqualTo(req.Id));

        // Non-HostAdmin (ReviewerOnly) is forbidden from approving
        var exRole = Assert.ThrowsAsync<DomainError>(async () =>
            await h.Escalation.ApproveAsync(TenantId, req.Id, ReviewerOnly));
        Assert.That(exRole!.Name, Is.EqualTo("forbidden-waiver-role"));

        // Duration > 72h is rejected
        var exDur = Assert.ThrowsAsync<DomainError>(async () =>
            await h.Escalation.ApproveAsync(TenantId, req.Id, HostAdmin, durationHours: 96));
        Assert.That(exDur!.Name, Is.EqualTo("invalid-waiver-duration"));

        // HostAdmin approves -> grants worker waiver + notifies WhatsApp
        var approved = await h.Escalation.ApproveAsync(TenantId, req.Id, HostAdmin, durationHours: 72, justification: "06:00 AM gate-line clearance");
        Assert.That(approved.Status, Is.EqualTo(EmergencyWaiverRequestStatus.Approved));
        Assert.That(approved.WaiverExpiresAtUtc, Is.Not.Null);

        var worker = await h.ReadStore.GetWorkerByIdAsync(TenantId, h.WorkerId);
        Assert.That(worker!.Waivers.Any(w => w.RuleCode == "AR-ART-NOREP" && w.ExpiresAtUtc > DateTimeOffset.UtcNow), Is.True);

        // Verify WhatsApp notification bridge forwards approval to contractor phone
        var grantedNotif = h.Notifications.Dispatched.Last(n => n.EventType == NotificationEventType.EmergencyWaiverGranted);
        await h.Bridge.NotifyRejectionAsync(grantedNotif);
        Assert.That(h.Sender.TextMessages.Any(m => m.Phone == phone && m.Text.Contains("APROBADA")), Is.True);
    }

    [Test]
    public async Task HostAdminDenial_MarksDenied_AndNotifiesWhatsApp()
    {
        var h = await BuildHarnessAsync();
        var phone = "5491177665544";
        var req = await h.Escalation.RequestAsync(
            TenantId, OrgId, Guid.NewGuid(), RuleSubjectScope.Worker, h.WorkerId.ToString(),
            "Juan Perez", "AR-ART-NOREP", "ART No Repeticion", ["blurry-scan"],
            null, HostAdmin, 24, phone, "en");

        var denied = await h.Escalation.DenyAsync(TenantId, req.Id, "Policy expired last month", HostAdmin);
        Assert.That(denied.Status, Is.EqualTo(EmergencyWaiverRequestStatus.Denied));
        Assert.That(denied.ResolutionNote, Is.EqualTo("Policy expired last month"));

        var deniedNotif = h.Notifications.Dispatched.Single(n => n.EventType == NotificationEventType.EmergencyWaiverDenied);
        await h.Bridge.NotifyRejectionAsync(deniedNotif);
        Assert.That(h.Sender.TextMessages.Any(m => m.Phone == phone && m.Text.Contains("DENIED")), Is.True);
    }

    [Test]
    public async Task HostReviews_RendersPendingEmergencyWaiverQueue_AndApprovesInOneClick()
    {
        var h = await BuildHarnessAsync();
        var req = await h.Escalation.RequestAsync(
            TenantId, OrgId, Guid.NewGuid(), RuleSubjectScope.Worker, h.WorkerId.ToString(),
            "Juan Perez", "AR-ART-NOREP", "ART No Repeticion", ["no-repetition-clause-missing"],
            "Blurry photo at gate 06:00 AM", HostAdmin, 72, "5491199887766", "es");

        using var ctx = new BunitContext();
        ctx.Services.AddSingleton<IGatePassReadStore>(h.ReadStore);
        ctx.Services.AddSingleton<ISender>(h.Bus);
        ctx.Services.AddSingleton(h.PreVerifier);
        ctx.Services.AddSingleton<IDocumentPreVerificationStore>(h.PreVerifyStore);
        ctx.Services.AddSingleton(h.AiConfigService);
        ctx.Services.AddSingleton<IUiLocalizer, UiLocalizer>();
        ctx.Services.AddSingleton<IEmergencyWaiverRequestStore>(h.WaiverStore);
        ctx.Services.AddSingleton(h.Escalation);
        ctx.Services.AddSingleton<ICurrentActorService>(new StaticActorService(HostAdmin));

        var cut = ctx.Render<HostReviews>();
        Assert.That(cut.Markup, Does.Contain("Emergency Waiver Escalations"));
        Assert.That(cut.Markup, Does.Contain("Juan Perez"));
        Assert.That(cut.Markup, Does.Contain("WhatsApp Escalation"));

        var approveBtn = cut.FindAll("button").First(b => b.TextContent.Contains("Approve 72h Waiver"));
        await cut.InvokeAsync(() => approveBtn.Click());

        var updated = await h.WaiverStore.GetByIdAsync(TenantId, req.Id);
        Assert.That(updated!.Status, Is.EqualTo(EmergencyWaiverRequestStatus.Approved));
        Assert.That(cut.Markup, Does.Contain("Approved 72h emergency waiver"));
    }

    private sealed class CapturingSender : IWhatsAppSender
    {
        public List<(string Phone, string Text)> TextMessages { get; } = [];
        public List<(string Phone, string Body, IReadOnlyList<WhatsAppReplyButton> Buttons)> InteractiveMessages { get; } = [];

        public Task SendTextAsync(string toPhone, string text, CancellationToken ct = default)
        {
            TextMessages.Add((toPhone, text));
            return Task.CompletedTask;
        }

        public Task SendInteractiveButtonsAsync(string toPhone, string bodyText, IReadOnlyList<WhatsAppReplyButton> buttons, CancellationToken ct = default)
        {
            InteractiveMessages.Add((toPhone, bodyText, buttons));
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingNotifications : INotificationDispatcher
    {
        public List<NotificationPayload> Dispatched { get; } = [];
        public Task DispatchAsync(NotificationPayload payload, CancellationToken ct = default)
        {
            Dispatched.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class StubMediaSource : IWhatsAppMediaSource
    {
        private readonly Dictionary<string, MediaFetchResult> _items = [];
        public void Add(string mediaId, MediaFetchResult res) => _items[mediaId] = res;
        public Task<MediaFetchResult> FetchAsync(string mediaId, CancellationToken ct = default) =>
            Task.FromResult(_items.TryGetValue(mediaId, out var r) ? r : MediaFetchResult.Reject("not-found"));
    }

    private sealed class StaticActorService(TenantActorContext actor) : ICurrentActorService
    {
        private readonly ActorContext _current = new(actor.ActorId, actor.DisplayName, DocumentRole.Admin);

        public bool IsAuthenticated => true;
        public ActorContext Current => _current;
        public TenantActorContext TenantActor => actor;
        public Task<ActorContext> RefreshAsync() => Task.FromResult(_current);
    }

    private sealed record Harness(
        InMemoryBus Bus,
        InMemoryGatePassReadStore ReadStore,
        InMemoryWhatsAppSessionStore Sessions,
        InMemoryEmergencyWaiverRequestStore WaiverStore,
        EmergencyWaiverEscalationService Escalation,
        WhatsAppContactDirectory Contacts,
        WhatsAppIngestService Ingest,
        WhatsAppNotificationBridge Bridge,
        CapturingSender Sender,
        CapturingNotifications Notifications,
        StubMediaSource MediaSource,
        CredentialPreVerificationCoordinator PreVerifier,
        InMemoryDocumentPreVerificationStore PreVerifyStore,
        TenantAiConfigService AiConfigService,
        Guid WorkerId);

    private static async Task<Harness> BuildHarnessAsync()
    {
        var bus = new InMemoryBus();
        var eventStore = new InMemoryEventStore(bus);
        var readStore = new InMemoryGatePassReadStore();
        var notifications = new CapturingNotifications();
        new GatePassReadModelProjector(readStore).RegisterOn(bus);
        new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(eventStore),
            new Repository<ContractorOrgAggregate>(eventStore),
            new Repository<ContractorWorkerAggregate>(eventStore),
            new Repository<EquipmentAssetAggregate>(eventStore),
            new Repository<ComplianceCredentialAggregate>(eventStore),
            notifications).RegisterOn(bus);

        var blobs = new InMemoryBlobStorage(new BlobStorageOptions());
        var preVerifyStore = new InMemoryDocumentPreVerificationStore();
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"Latam:HostTaxIds:{TenantId}"] = HostCuit })
            .Build();
        var aiConfigService = new TenantAiConfigService(
            new InMemoryTenantAiConfigStore(),
            new AiPreVerificationOptions(),
            new AiSecretProtector(Encoding.UTF8.GetBytes("test-secret-key-for-waiver-tests")));
        var preVerifier = new CredentialPreVerificationCoordinator(
            readStore, blobs, new LocalHeuristicPreVerifier(), preVerifyStore, cfg);

        var waiverStore = new InMemoryEmergencyWaiverRequestStore();
        var escalation = new EmergencyWaiverEscalationService(waiverStore, readStore, bus, notifications);
        var sessions = new InMemoryWhatsAppSessionStore();
        var paymentEval = new PaymentClearanceEvaluator(readStore);
        var engine = new WhatsAppConversationEngine(sessions, readStore, blobs, paymentEval, bus, preVerifier, escalation);
        var contacts = new WhatsAppContactDirectory(new InMemoryWhatsAppContactStore());
        var sender = new CapturingSender();
        var mediaSource = new StubMediaSource();
        var ingest = new WhatsAppIngestService(
            contacts, paymentEval, mediaSource, new NoOpMalwareScanner(),
            new InMemoryWhatsAppMessageDeduper(), new WhatsAppRateLimiter(100), sender, cfg, engine);
        var bridge = new WhatsAppNotificationBridge(contacts, sender, cfg, NullLogger<WhatsAppNotificationBridge>.Instance);

        var provisioner = new LatamCountryPackProvisioner(bus, readStore);
        await provisioner.ProvisionAsync(TenantId, "AR", HostAdmin);
        var now = DateTimeOffset.UtcNow;
        await bus.SendAsync(new RegisterContractorOrgCommand(
            Guid.NewGuid(), TenantId, OrgId, "Apex Waiver SRL", HostCuit, false, ["plant-north"],
            now.AddDays(-10), now.AddDays(300), HostAdmin));
        var workerId = Guid.NewGuid();
        await bus.SendAsync(new RegisterWorkerCommand(
            workerId, TenantId, OrgId, "Juan Perez", "30111222", ["ar-base-entry", "ar-height-work"], null, HostAdmin));

        return new Harness(
            bus, readStore, sessions, waiverStore, escalation, contacts, ingest, bridge,
            sender, notifications, mediaSource, preVerifier, preVerifyStore, aiConfigService, workerId);
    }
}
