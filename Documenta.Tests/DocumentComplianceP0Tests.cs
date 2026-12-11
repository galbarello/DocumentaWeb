using Documenta.Domain.Documents;
using Documenta.Domain.ReadModels;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web.Auth;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class DocumentComplianceP0Tests
{
    private static readonly ActorContext AliceEditor = new("alice", "Alice Chen", DocumentRole.Editor);
    private static readonly ActorContext BobApprover = new("bob", "Bob Martinez", DocumentRole.Approver);
    private static readonly ActorContext CarolAuditor = new("carol", "Carol Okafor", DocumentRole.Auditor);
    private static readonly ActorContext DanViewer = new("dan", "Dan Patel", DocumentRole.Viewer);
    private static readonly ActorContext AdminUser = new("admin", "Workspace Admin", DocumentRole.Admin);

    private InMemoryBus _bus = null!;
    private InMemoryEventStore _store = null!;
    private InMemoryDocumentReadStore _readStore = null!;
    private DocumentReadModelProjector _projector = null!;
    private DocumentTimeTravelService _timeTravel = null!;
    private DocumentDiffService _diffService = null!;

    [SetUp]
    public void SetUp()
    {
        _bus = new InMemoryBus();
        _store = new InMemoryEventStore(_bus);
        _readStore = new InMemoryDocumentReadStore();
        _projector = new DocumentReadModelProjector(_readStore);
        _projector.RegisterOn(_bus);

        _timeTravel = new DocumentTimeTravelService(_store);
        _diffService = new DocumentDiffService(_timeTravel);

        var repository = new Repository<DocumentAggregate>(_store);
        var handlers = new DocumentCommandHandlers(repository, _timeTravel);
        handlers.RegisterOn(_bus);
    }

    [Test]
    public async Task F1_ActorAttribution_StampsActorAndChangeReasonIntoAuditLog()
    {
        var id = Guid.NewGuid();
        await _bus.SendAsync(new CreateDocumentCommand(id, "Security Policy", "Initial text", AliceEditor, "Q4 policy creation"));
        await _bus.SendAsync(new RenameDocumentCommand(id, "Security Policy v2", expectedVersion: 0, AliceEditor, "Clarified title"));

        var doc = _readStore.GetDocument(id);
        Assert.That(doc, Is.Not.Null);
        Assert.That(doc!.LastModifiedBy, Is.EqualTo("Alice Chen"));

        var audit = _readStore.GetAuditEventsForDocument(id);
        Assert.That(audit, Has.Count.EqualTo(2));
        Assert.That(audit[0].ActorId, Is.EqualTo("alice"));
        Assert.That(audit[0].ActorDisplayName, Is.EqualTo("Alice Chen"));
        Assert.That(audit[0].ChangeReason, Is.EqualTo("Q4 policy creation"));
        Assert.That(audit[1].ChangeReason, Is.EqualTo("Clarified title"));
    }

    [Test]
    public async Task F1_RbacAuthorization_EnforcesRolePermissions()
    {
        var id = Guid.NewGuid();

        var viewerEx = Assert.ThrowsAsync<DomainError>(
            async () => await _bus.SendAsync(new CreateDocumentCommand(id, "Blocked", "", DanViewer)));
        Assert.That(viewerEx!.Name, Is.EqualTo("forbidden"));

        var auditorEx = Assert.ThrowsAsync<DomainError>(
            async () => await _bus.SendAsync(new CreateDocumentCommand(id, "Blocked", "", CarolAuditor)));
        Assert.That(auditorEx!.Name, Is.EqualTo("forbidden"));

        await _bus.SendAsync(new CreateDocumentCommand(id, "Allowed", "Body", AliceEditor));

        var editorPublishEx = Assert.ThrowsAsync<DomainError>(
            async () => await _bus.SendAsync(new PublishDocumentCommand(id, expectedVersion: 0, actor: AliceEditor)));
        Assert.That(editorPublishEx!.Name, Is.EqualTo("forbidden"));

        var approverEditEx = Assert.ThrowsAsync<DomainError>(
            async () => await _bus.SendAsync(new RenameDocumentCommand(id, "Nope", expectedVersion: 0, BobApprover)));
        Assert.That(approverEditEx!.Name, Is.EqualTo("forbidden"));

        await _bus.SendAsync(new ArchiveDocumentCommand(id, expectedVersion: 0, BobApprover));
        Assert.That(_readStore.GetDocument(id)!.Status, Is.EqualTo(DocumentStatus.Archived));
    }

    [Test]
    public void F1_UserDirectory_AuthenticatesValidCredentialsAndRejectsInvalid()
    {
        var directory = new UserDirectory(new AuthOptions());

        var valid = directory.Authenticate("alice", "documenta");
        Assert.That(valid, Is.Not.Null);
        Assert.That(valid!.ActorId, Is.EqualTo("alice"));
        Assert.That(valid.Role, Is.EqualTo(DocumentRole.Editor));

        Assert.That(directory.Authenticate("alice", "wrong"), Is.Null);
        Assert.That(directory.Authenticate("unknown", "documenta"), Is.Null);
    }

    [Test]
    public async Task F3_DiffAndNonDestructiveRestore_ComputesDiffAndPreservesHashChain()
    {
        var id = Guid.NewGuid();
        await _bus.SendAsync(new CreateDocumentCommand(id, "Runbook v0", "Line 1\nLine 2\nLine 3", AliceEditor));
        await _bus.SendAsync(new AddDocumentTagCommand(id, "ops", expectedVersion: 0, AliceEditor));
        await _bus.SendAsync(new RenameDocumentCommand(id, "Runbook v2", expectedVersion: 1, AliceEditor));
        await _bus.SendAsync(new UpdateDocumentContentCommand(id, "Line 1\nLine 2 updated\nLine 3\nLine 4", expectedVersion: 2, AliceEditor));

        var diff = await _diffService.CompareVersionsAsync(id, fromVersion: 0, toVersion: 3);
        Assert.That(diff.TitleChanged, Is.True);
        Assert.That(diff.OldTitle, Is.EqualTo("Runbook v0"));
        Assert.That(diff.NewTitle, Is.EqualTo("Runbook v2"));
        Assert.That(diff.AddedTags, Is.EqualTo(new[] { "ops" }));
        Assert.That(diff.AddedLineCount, Is.EqualTo(2));
        Assert.That(diff.RemovedLineCount, Is.EqualTo(1));

        await _bus.SendAsync(new RestoreDocumentVersionCommand(id, targetVersion: 0, expectedVersion: 3, AliceEditor, "Rollback accidental edits"));

        var restored = _readStore.GetDocument(id)!;
        Assert.That(restored.Title, Is.EqualTo("Runbook v0"));
        Assert.That(restored.Content, Is.EqualTo("Line 1\nLine 2\nLine 3"));
        Assert.That(restored.Tags, Is.Empty);
        Assert.That(restored.Version, Is.EqualTo(4));
        Assert.That(restored.Status, Is.EqualTo(DocumentStatus.Draft));

        var integrity = await _store.VerifyIntegrityAsync();
        Assert.That(integrity.IsValid, Is.True);
        Assert.That(integrity.VerifiedEvents, Is.EqualTo(5));
    }

    [Test]
    public async Task F4_ReviewAndApprovalLifecycle_EnforcesFourEyesLockingAndReviewCycle()
    {
        var id = Guid.NewGuid();
        await _bus.SendAsync(new CreateDocumentCommand(id, "SOC 2 Policy", "Control details", AdminUser));
        await _bus.SendAsync(new SubmitForReviewCommand(id, expectedVersion: 0, reviewCycleDays: 90, AdminUser));

        // Locked while InReview
        var lockedEx = Assert.ThrowsAsync<DomainError>(
            async () => await _bus.SendAsync(new RenameDocumentCommand(id, "Sneaky Edit", expectedVersion: 1, AdminUser)));
        Assert.That(lockedEx!.Name, Is.EqualTo("document-in-review"));

        // Four-eyes rule prevents submitter from self-approving
        var fourEyesEx = Assert.ThrowsAsync<DomainError>(
            async () => await _bus.SendAsync(new ApproveAndPublishCommand(id, expectedVersion: 1, actor: AdminUser)));
        Assert.That(fourEyesEx!.Name, Is.EqualTo("four-eyes-violation"));

        // Independent Approver requests changes -> unlocks back to Draft
        await _bus.SendAsync(new RequestChangesCommand(id, expectedVersion: 1, "Add incident escalation SLA", BobApprover));
        var draftAgain = _readStore.GetDocument(id)!;
        Assert.That(draftAgain.Status, Is.EqualTo(DocumentStatus.Draft));
        Assert.That(draftAgain.LastReviewComment, Is.EqualTo("Add incident escalation SLA"));

        // Editor updates, re-submits, and Bob approves
        await _bus.SendAsync(new UpdateDocumentContentCommand(id, "Control details + SLA", expectedVersion: 2, AliceEditor));
        await _bus.SendAsync(new SubmitForReviewCommand(id, expectedVersion: 3, reviewCycleDays: 60, AliceEditor));
        await _bus.SendAsync(new ApproveAndPublishCommand(id, expectedVersion: 4, actor: BobApprover));

        var published = _readStore.GetDocument(id)!;
        Assert.That(published.Status, Is.EqualTo(DocumentStatus.Published));
        Assert.That(published.ReviewCycleDays, Is.EqualTo(60));
        Assert.That(published.NextReviewDueUtc, Is.Not.Null);
        Assert.That(published.IsReviewOverdue(DateTimeOffset.UtcNow.AddDays(61)), Is.True);
        Assert.That(published.IsReviewOverdue(DateTimeOffset.UtcNow.AddDays(10)), Is.False);

        // Startup projection catch-up reproduces identical state
        var rebuiltStore = new InMemoryDocumentReadStore();
        var rebuiltProjector = new DocumentReadModelProjector(rebuiltStore);
        await rebuiltProjector.RebuildFromStoreAsync(_store);

        var rehydrated = rebuiltStore.GetDocument(id)!;
        Assert.That(rehydrated.Status, Is.EqualTo(DocumentStatus.Published));
        Assert.That(rehydrated.ReviewCycleDays, Is.EqualTo(60));
        Assert.That(rehydrated.LastModifiedBy, Is.EqualTo("Bob Martinez"));
    }
}
