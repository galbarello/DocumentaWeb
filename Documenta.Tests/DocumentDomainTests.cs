using Documenta.Domain.Documents;
using Documenta.Domain.ReadModels;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class DocumentDomainTests
{
    private InMemoryBus _bus = null!;
    private InMemoryEventStore _store = null!;
    private InMemoryDocumentReadStore _readStore = null!;
    private DocumentReadModelProjector _projector = null!;
    private DocumentTimeTravelService _timeTravel = null!;

    [SetUp]
    public void SetUp()
    {
        _bus = new InMemoryBus();
        _store = new InMemoryEventStore(_bus);
        _readStore = new InMemoryDocumentReadStore();
        _projector = new DocumentReadModelProjector(_readStore);
        _projector.RegisterOn(_bus);

        var repository = new Repository<DocumentAggregate>(_store);
        var handlers = new DocumentCommandHandlers(repository);
        handlers.RegisterOn(_bus);

        _timeTravel = new DocumentTimeTravelService(_store);
    }

    [Test]
    public async Task FullDocumentLifecycle_ProjectsStateAndAuditLog()
    {
        var id = Guid.NewGuid();

        await _bus.SendAsync(new CreateDocumentCommand(id, "Initial Spec", "Draft body"));
        await _bus.SendAsync(new RenameDocumentCommand(id, "Final Spec", expectedVersion: 0));
        await _bus.SendAsync(new AddDocumentTagCommand(id, "CQRS", expectedVersion: 1));
        await _bus.SendAsync(new UpdateDocumentContentCommand(id, "Updated body", expectedVersion: 2));
        await _bus.SendAsync(new PublishDocumentCommand(id, expectedVersion: 3));

        var doc = _readStore.GetDocument(id);
        Assert.That(doc, Is.Not.Null);
        Assert.That(doc!.Title, Is.EqualTo("Final Spec"));
        Assert.That(doc.Content, Is.EqualTo("Updated body"));
        Assert.That(doc.Status, Is.EqualTo(DocumentStatus.Published));
        Assert.That(doc.Tags, Is.EqualTo(new[] { "cqrs" }));
        Assert.That(doc.Version, Is.EqualTo(4));

        var audit = _readStore.GetAuditEventsForDocument(id);
        Assert.That(audit, Has.Count.EqualTo(5));
        Assert.That(audit.Select(a => a.EventType), Is.EqualTo(new[]
        {
            nameof(DocumentCreatedEvent),
            nameof(DocumentRenamedEvent),
            nameof(DocumentTagAddedEvent),
            nameof(DocumentContentUpdatedEvent),
            nameof(DocumentPublishedEvent)
        }));
    }

    [Test]
    public async Task ArchivedDocument_RejectsFurtherEditsWithDomainError()
    {
        var id = Guid.NewGuid();
        await _bus.SendAsync(new CreateDocumentCommand(id, "Immutable Doc"));
        await _bus.SendAsync(new ArchiveDocumentCommand(id, expectedVersion: 0));

        var ex = Assert.ThrowsAsync<DomainError>(
            async () => await _bus.SendAsync(new RenameDocumentCommand(id, "Attempt", expectedVersion: 1)));

        Assert.That(ex!.Name, Is.EqualTo("document-archived"));
    }

    [Test]
    public async Task TimeTravel_ReplaysExactHistoricalSnapshot()
    {
        var id = Guid.NewGuid();
        await _bus.SendAsync(new CreateDocumentCommand(id, "v0 Title", "v0 Content"));
        await _bus.SendAsync(new RenameDocumentCommand(id, "v1 Title", expectedVersion: 0));
        await _bus.SendAsync(new UpdateDocumentContentCommand(id, "v2 Content", expectedVersion: 1));
        await _bus.SendAsync(new PublishDocumentCommand(id, expectedVersion: 2));

        var v0 = await _timeTravel.ReplayToVersionAsync(id, targetVersion: 0);
        var v1 = await _timeTravel.ReplayToVersionAsync(id, targetVersion: 1);

        Assert.That(v0.Title, Is.EqualTo("v0 Title"));
        Assert.That(v0.Content, Is.EqualTo("v0 Content"));
        Assert.That(v0.Status, Is.EqualTo(DocumentStatus.Draft));

        Assert.That(v1.Title, Is.EqualTo("v1 Title"));
        Assert.That(v1.Content, Is.EqualTo("v0 Content"));
        Assert.That(v1.Status, Is.EqualTo(DocumentStatus.Draft));
    }

    [Test]
    public async Task RebuildFromStoreAsync_RehydratesReadModelAfterRestart()
    {
        var id = Guid.NewGuid();
        await _bus.SendAsync(new CreateDocumentCommand(id, "Persisted Doc", "Survives restart"));
        await _bus.SendAsync(new AddDocumentTagCommand(id, "mongo", expectedVersion: 0));

        var freshReadStore = new InMemoryDocumentReadStore();
        var freshProjector = new DocumentReadModelProjector(freshReadStore);

        await freshProjector.RebuildFromStoreAsync(_store);

        var rehydrated = freshReadStore.GetDocument(id);
        Assert.That(rehydrated, Is.Not.Null);
        Assert.That(rehydrated!.Title, Is.EqualTo("Persisted Doc"));
        Assert.That(rehydrated.Tags, Is.EqualTo(new[] { "mongo" }));
        Assert.That(freshReadStore.GetStats().TotalEvents, Is.EqualTo(2));
    }
}
