using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Auth;
using Documenta.Web.Components.Pages;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class BlazorUiTests
{
    private sealed class ThrowingVerifyEventStore(
        IEventStore inner,
        Exception exceptionToThrow,
        bool shouldThrow = true) : IEventStore
    {
        public bool ShouldThrow { get; set; } = shouldThrow;

        public Task SaveEventsAsync(
            Guid aggregateId,
            IEnumerable<Event> events,
            int expectedVersion,
            CancellationToken cancellationToken = default) =>
            inner.SaveEventsAsync(aggregateId, events, expectedVersion, cancellationToken);

        public Task<IReadOnlyList<Event>> GetEventsForAggregateAsync(
            Guid aggregateId,
            CancellationToken cancellationToken = default) =>
            inner.GetEventsForAggregateAsync(aggregateId, cancellationToken);

        public Task<IReadOnlyList<StoredEventEnvelope>> GetAllEventsAsync(
            CancellationToken cancellationToken = default) =>
            inner.GetAllEventsAsync(cancellationToken);

        public Task<IntegrityVerificationResult> VerifyIntegrityAsync(
            CancellationToken cancellationToken = default) =>
            ShouldThrow
                ? Task.FromException<IntegrityVerificationResult>(exceptionToThrow)
                : inner.VerifyIntegrityAsync(cancellationToken);

        public Task<IntegrityVerificationResult> VerifyIntegrityAsync(
            bool allowLegacyUnhashed,
            CancellationToken cancellationToken = default) =>
            ShouldThrow
                ? Task.FromException<IntegrityVerificationResult>(exceptionToThrow)
                : inner.VerifyIntegrityAsync(allowLegacyUnhashed, cancellationToken);
    }

    private static (BunitContext Context, InMemoryBus Bus, InMemoryDocumentReadStore ReadStore) CreateContext() =>
        CreateContextWithStore(null);

    private static (BunitContext Context, InMemoryBus Bus, InMemoryDocumentReadStore ReadStore, InMemoryEventStore Store) CreateDetailedContext(
        Func<IEventStore, IEventStore>? wrapStore = null,
        ActorContext? currentActor = null)
    {
        var ctx = new BunitContext();
        var bus = new InMemoryBus();
        var rawStore = new InMemoryEventStore(bus);
        IEventStore store = wrapStore is null ? rawStore : wrapStore(rawStore);
        var readStore = new InMemoryDocumentReadStore();
        var projector = new DocumentReadModelProjector(readStore);
        projector.RegisterOn(bus);

        var timeTravel = new DocumentTimeTravelService(store);
        var repository = new Repository<DocumentAggregate>(store);
        var handlers = new DocumentCommandHandlers(repository, timeTravel);
        handlers.RegisterOn(bus);

        var gatePassStore = new InMemoryGatePassReadStore();
        var gatePassProjector = new GatePassReadModelProjector(gatePassStore);
        gatePassProjector.RegisterOn(bus);
        var gatePassHandlers = new GatePassCommandHandlers(
            new Repository<ComplianceProfileAggregate>(store),
            new Repository<ContractorOrgAggregate>(store),
            new Repository<ContractorWorkerAggregate>(store),
            new Repository<EquipmentAssetAggregate>(store),
            new Repository<ComplianceCredentialAggregate>(store));
        gatePassHandlers.RegisterOn(bus);
        var clearanceEvaluator = new ClearanceEvaluator(gatePassStore);
        var expiryAlertStore = new InMemoryExpiryAlertStore();
        var expiryAlertEvaluator = new ExpiryAlertEvaluator(gatePassStore, expiryAlertStore);

        var actor = currentActor ?? ActorContext.System;
        ctx.Services.AddSingleton<IBus>(bus);
        ctx.Services.AddSingleton<ISender>(bus);
        ctx.Services.AddSingleton<IPublisher>(bus);
        ctx.Services.AddSingleton(store);
        ctx.Services.AddSingleton(readStore);
        ctx.Services.AddSingleton<IDocumentReadStore>(readStore);
        ctx.Services.AddSingleton<IGatePassReadStore>(gatePassStore);
        ctx.Services.AddSingleton<IExpiryAlertStore>(expiryAlertStore);
        ctx.Services.AddSingleton<Documenta.Web.Localization.IUiLocalizer, Documenta.Web.Localization.UiLocalizer>();
        ctx.Services.AddSingleton(expiryAlertEvaluator);
        ctx.Services.AddSingleton(clearanceEvaluator);
        ctx.Services.AddSingleton(timeTravel);
        ctx.Services.AddSingleton(new DocumentDiffService(timeTravel));
        ctx.Services.AddSingleton(new SampleDataSeeder(bus));
        ctx.Services.AddSingleton(new GatePassSampleSeeder(bus, gatePassStore));
        ctx.Services.AddSingleton(new StorageRuntimeInfo("InMemory", false));
        ctx.Services.AddSingleton<ICurrentActorService>(new StaticCurrentActorService(actor));
        ctx.Services.AddSingleton(new UserDirectory(new AuthOptions()));

        return (ctx, bus, readStore, rawStore);
    }

    private static (BunitContext Context, InMemoryBus Bus, InMemoryDocumentReadStore ReadStore) CreateContextWithStore(
        Func<IEventStore, IEventStore>? wrapStore)
    {
        var (ctx, bus, readStore, _) = CreateDetailedContext(wrapStore);
        return (ctx, bus, readStore);
    }

    [Test]
    public async Task HostPoliciesPage_DisplaysSeededDocumentsAndFiltersByStatus()
    {
        var (ctx, bus, _) = CreateContext();
        using var _ = ctx;

        var draftId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(draftId, "Draft Guide", "WIP"));
        await bus.SendAsync(new CreateDocumentCommand(pubId, "Published Guide", "Ready"));
        await bus.SendAsync(new PublishDocumentCommand(pubId, expectedVersion: 0));

        var cut = ctx.Render<HostPolicies>();

        Assert.That(cut.Markup, Does.Contain("Draft Guide"));
        Assert.That(cut.Markup, Does.Contain("Published Guide"));

        var publishedFilter = cut.FindAll("button.pill").First(b => b.TextContent.Trim() == "Published");
        publishedFilter.Click();

        Assert.That(cut.Markup, Does.Contain("Published Guide"));
        Assert.That(cut.Markup, Does.Not.Contain("Draft Guide"));
    }

    [Test]
    public async Task DocumentDetail_DisplaysEventAuditAndSupportsTimeTravelReplay()
    {
        var (ctx, bus, _) = CreateContext();
        using var _ = ctx;

        var id = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(id, "Original Title", "Version zero body"));
        await bus.SendAsync(new RenameDocumentCommand(id, "Revised Title", expectedVersion: 0));

        var cut = ctx.Render<DocumentDetail>(parameters => parameters.Add(p => p.Id, id));

        Assert.That(cut.Find("h1").TextContent, Is.EqualTo("Revised Title"));
        Assert.That(cut.Markup, Does.Contain("DocumentCreatedEvent"));
        Assert.That(cut.Markup, Does.Contain("DocumentRenamedEvent"));

        var replayV0Button = cut.FindAll("button").First(b => b.TextContent.Trim() == "Replay v0");
        replayV0Button.Click();

        Assert.That(cut.Find("h1").TextContent, Is.EqualTo("Original Title"));
        Assert.That(cut.Markup, Does.Contain("Time-Travel Preview:"));
    }

    [Test]
    public async Task EventStream_RendersRecordedDomainEvents()
    {
        var (ctx, bus, _) = CreateContext();
        using var _ = ctx;

        var id = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(id, "Audit Target", "Body"));

        var cut = ctx.Render<EventStream>();

        Assert.That(cut.Markup, Does.Contain("DocumentCreatedEvent"));
        Assert.That(cut.Markup, Does.Contain("Created document 'Audit Target'"));
    }

    [Test]
    public async Task Status_VerifyAuditChain_ValidStore_RendersSuccessBannerAndSummaryCounts()
    {
        var (ctx, bus, _, _) = CreateDetailedContext();
        using var _ = ctx;

        var doc1 = Guid.NewGuid();
        var doc2 = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(doc1, "Alpha", "Body A"));
        await bus.SendAsync(new RenameDocumentCommand(doc1, "Alpha v2", expectedVersion: 0));
        await bus.SendAsync(new CreateDocumentCommand(doc2, "Beta", "Body B"));

        var cut = ctx.Render<Status>();

        var verifyButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Verify Audit Chain");
        verifyButton.Click();

        var successAlert = cut.Find(".alert.alert-success[role=\"status\"]");
        Assert.That(successAlert.TextContent, Does.Contain("3 event(s) across 2 aggregate(s)"));

        var statLabels = cut.FindAll(".stat-card").ToDictionary(
            card => card.QuerySelector(".stat-label")!.TextContent.Trim(),
            card => card.QuerySelector(".stat-value")!.TextContent.Trim());

        Assert.That(statLabels["Total Checked"], Is.EqualTo("3"));
        Assert.That(statLabels["Verified"], Is.EqualTo("3"));
        Assert.That(statLabels["Unhashed"], Is.EqualTo("0"));
        Assert.That(statLabels["Aggregates"], Is.EqualTo("2"));
        Assert.That(statLabels.ContainsKey("Verified At (UTC)"), Is.True);
        Assert.That(cut.FindAll(".audit-table"), Is.Empty);
    }

    [Test]
    public async Task Status_VerifyAuditChain_TamperedStore_RendersErrorBannerAndCompromisedTable()
    {
        var (ctx, bus, _, rawStore) = CreateDetailedContext();
        using var _ = ctx;

        var docId = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(docId, "Original", "Content"));
        await bus.SendAsync(new RenameDocumentCommand(docId, "Updated", expectedVersion: 0));

        var tamperedDoc = rawStore.GetStoredDocumentsSnapshot().Single(d => d.AggregateId == docId && d.Version == 1);
        var actualStoredHash = tamperedDoc.EventHash;
        tamperedDoc.Payload = "{\"title\":\"tampered-ui-payload\"}";
        var expectedRecomputedHash = EventHashCalculator.ComputeHash(tamperedDoc);

        var cut = ctx.Render<Status>();

        var verifyButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Verify Audit Chain");
        verifyButton.Click();

        var errorAlert = cut.Find(".alert.alert-error[role=\"alert\"]");
        Assert.That(errorAlert.TextContent, Does.Contain("1 compromised event(s) detected across 1 aggregate(s)"));

        var table = cut.Find("table.audit-table");
        var link = table.QuerySelector($"a[href=\"/documents/{docId}\"]");
        Assert.That(link, Is.Not.Null);
        Assert.That(link!.TextContent.Trim(), Is.EqualTo(docId.ToString()));

        var tableText = table.TextContent;
        Assert.That(tableText, Does.Contain("v1"));
        Assert.That(tableText, Does.Contain(nameof(DocumentRenamedEvent)));
        Assert.That(tableText, Does.Contain("EventHash mismatch"));
        Assert.That(tableText, Does.Contain(expectedRecomputedHash));
        Assert.That(tableText, Does.Contain(actualStoredHash));
    }

    [Test]
    public void Status_VerifyAuditChain_WhenStoreThrows_RendersErrorAlert()
    {
        var (ctx, _, _, _) = CreateDetailedContext(
            inner => new ThrowingVerifyEventStore(inner, new InvalidOperationException("Simulated verification failure")));
        using var _ = ctx;

        var cut = ctx.Render<Status>();

        var verifyButton = cut.FindAll("button").Single(b => b.TextContent.Trim() == "Verify Audit Chain");
        verifyButton.Click();

        var errorAlert = cut.Find(".alert.alert-error");
        Assert.That(errorAlert.TextContent, Does.Contain("Audit chain verification failed: Simulated verification failure"));
        Assert.That(cut.FindAll(".audit-table"), Is.Empty);
    }

    [Test]
    public async Task Status_VerifyAuditChain_WhenStoreThrowsAfterPriorSuccess_ClearsStaleResultAndRendersErrorAlert()
    {
        ThrowingVerifyEventStore? wrapper = null;
        var (ctx, bus, _, _) = CreateDetailedContext(inner =>
        {
            wrapper = new ThrowingVerifyEventStore(
                inner,
                new InvalidOperationException("Transient store outage"),
                shouldThrow: false);
            return wrapper;
        });
        using var _ = ctx;

        await bus.SendAsync(new CreateDocumentCommand(Guid.NewGuid(), "Healthy Doc", "Body"));

        var cut = ctx.Render<Status>();

        // First verification succeeds
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Verify Audit Chain").Click();
        Assert.That(cut.FindAll(".alert.alert-success[role=\"status\"]"), Has.Count.EqualTo(1));
        Assert.That(cut.Markup, Does.Contain("Total Checked"));

        // Second verification throws; stale success banner and audit metrics must be cleared
        wrapper!.ShouldThrow = true;
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Verify Audit Chain").Click();

        var errorAlert = cut.Find(".alert.alert-error");
        Assert.That(errorAlert.TextContent, Does.Contain("Audit chain verification failed: Transient store outage"));
        Assert.That(cut.FindAll(".alert.alert-success"), Is.Empty);
        Assert.That(cut.Markup, Does.Not.Contain("Audit chain verified:"));
        Assert.That(cut.Markup, Does.Not.Contain("Total Checked"));
        Assert.That(cut.FindAll(".audit-table"), Is.Empty);
    }

    [Test]
    public async Task DocumentDetail_CompareVersionsTab_DisplaysLineAndTitleDiff()
    {
        var (ctx, bus, _, _) = CreateDetailedContext();
        using var _ = ctx;

        var id = Guid.NewGuid();
        var alice = new ActorContext("alice", "Alice Chen", DocumentRole.Editor);
        await bus.SendAsync(new CreateDocumentCommand(id, "Policy v1", "Line A\nOld line", alice));
        await bus.SendAsync(new UpdateDocumentContentCommand(id, "Line A\nNew line", expectedVersion: 0, alice));

        var cut = ctx.Render<DocumentDetail>(parameters => parameters.Add(p => p.Id, id));

        var compareTab = cut.FindAll("button.pill").Single(b => b.TextContent.Trim() == "Compare Versions");
        compareTab.Click();

        Assert.That(cut.Markup, Does.Contain("v0"));
        Assert.That(cut.Markup, Does.Contain("Old line"));
        Assert.That(cut.Markup, Does.Contain("New line"));
        Assert.That(cut.FindAll(".diff-added"), Has.Count.EqualTo(1));
        Assert.That(cut.FindAll(".diff-removed"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task DocumentDetail_TimeTravelRestore_AppendsRestoredEvent()
    {
        var alice = new ActorContext("alice", "Alice Chen", DocumentRole.Editor);
        var (ctx, bus, readStore, _) = CreateDetailedContext(currentActor: alice);
        using var _ = ctx;

        var id = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(id, "Original Title", "Original Body", alice));
        await bus.SendAsync(new RenameDocumentCommand(id, "Wrong Title", expectedVersion: 0, alice));

        var cut = ctx.Render<DocumentDetail>(parameters => parameters.Add(p => p.Id, id));

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Replay v0").Click();
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Restore v0").Click();

        var doc = readStore.GetDocument(id);
        Assert.That(doc!.Title, Is.EqualTo("Original Title"));
        Assert.That(doc.Version, Is.EqualTo(2));
        Assert.That(cut.Markup, Does.Contain("DocumentRestoredEvent"));
    }

    [Test]
    public async Task DocumentDetail_FourEyesApproval_ShowsReviewBannerAndApprovesAsApprover()
    {
        var alice = new ActorContext("alice", "Alice Chen", DocumentRole.Editor);
        var bob = new ActorContext("bob", "Bob Martinez", DocumentRole.Approver);

        var (ctx, bus, readStore, _) = CreateDetailedContext(currentActor: bob);
        using var _ = ctx;

        var id = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(id, "Access Policy", "Policy text", alice));
        await bus.SendAsync(new SubmitForReviewCommand(id, expectedVersion: 0, reviewCycleDays: 90, alice));

        var cut = ctx.Render<DocumentDetail>(parameters => parameters.Add(p => p.Id, id));

        Assert.That(cut.Markup, Does.Contain("Pending Four-Eyes Approval:"));
        Assert.That(cut.Markup, Does.Contain("Alice Chen"));

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Approve & Publish").Click();

        var doc = readStore.GetDocument(id);
        Assert.That(doc!.Status, Is.EqualTo(DocumentStatus.Published));
        Assert.That(doc.LastModifiedBy, Is.EqualTo("Bob Martinez"));
        Assert.That(doc.NextReviewDueUtc, Is.Not.Null);
    }

    [Test]
    public async Task HostPoliciesPage_ViewerRole_HidesNewDocumentButtonAndShowsSignInLink()
    {
        var viewer = new ActorContext("dan", "Dan Patel", DocumentRole.Viewer);
        var (ctx, _, _, _) = CreateDetailedContext(currentActor: viewer);
        using var _ = ctx;

        var cut = ctx.Render<HostPolicies>();

        Assert.That(cut.Markup, Does.Not.Contain("+ New Document"));
        Assert.That(cut.Markup, Does.Contain("Switch to Editor"));
        await Task.CompletedTask;
    }

    [Test]
    public void GatePassHome_LoadsDemoDataAndRendersLiveClearanceMatrix()
    {
        var bob = new ActorContext("bob", "Bob Martinez", DocumentRole.Approver);
        var (ctx, _, _, _) = CreateDetailedContext(currentActor: bob);
        using var _ = ctx;

        var cut = ctx.Render<Home>();
        Assert.That(cut.Markup, Does.Contain("GatePass Compliance Hub"));

        var seedBtn = cut.FindAll("button").First(b => b.TextContent.Trim() == "Load GatePass Demo Data");
        seedBtn.Click();

        Assert.That(cut.Markup, Does.Contain("Juan Perez"));
        Assert.That(cut.Markup, Does.Contain("Maria Gomez"));
        Assert.That(cut.Markup, Does.Contain("Automated Ladder #L-42"));
        Assert.That(cut.Markup, Does.Contain("Carlos Mendez (Independent)"));
        Assert.That(cut.Markup, Does.Contain("Compliance Review Queue (1)"));

        // Approve Maria's pending work-at-height insurance -> review queue clears!
        var approveBtn = cut.FindAll("button").First(b => b.TextContent.Trim() == "Approve Credential");
        approveBtn.Click();

        Assert.That(cut.Markup, Does.Contain("Approved WORK-AT-HEIGHT-INS"));
        Assert.That(cut.Markup, Does.Not.Contain("Compliance Review Queue"));
    }
}
