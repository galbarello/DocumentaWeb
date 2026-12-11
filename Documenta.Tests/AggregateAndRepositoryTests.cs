using Documenta.Infrastructure;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class AggregateAndRepositoryTests
{
    private sealed class DocumentCreated(Guid id, string title) : Event
    {
        public Guid Id { get; } = id;
        public string Title { get; } = title;
    }

    private sealed class DocumentRenamed(Guid id, string title) : Event
    {
        public Guid Id { get; } = id;
        public string Title { get; } = title;
    }

    private sealed class DocumentAggregate : AggregateRoot
    {
        private Guid _id;

        public override Guid Id => _id;
        public string Title { get; private set; } = string.Empty;

        public DocumentAggregate()
        {
        }

        public DocumentAggregate(Guid id, string title)
        {
            ApplyChange(new DocumentCreated(id, title));
        }

        public void Rename(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                throw DomainError.Named("empty-title", "Title cannot be empty.");
            }

            ApplyChange(new DocumentRenamed(_id, title));
        }

        private void Apply(DocumentCreated e)
        {
            _id = e.Id;
            Title = e.Title;
        }

        private void Apply(DocumentRenamed e)
        {
            Title = e.Title;
        }
    }

    [Test]
    public async Task Repository_PersistsMarksCommittedAndRehydratesAggregate()
    {
        var store = new InMemoryEventStore();
        var repository = new Repository<DocumentAggregate>(store);
        var id = Guid.NewGuid();

        var doc = new DocumentAggregate(id, "Initial");
        doc.Rename("Revised");

        Assert.That(doc.Version, Is.EqualTo(-1));
        Assert.That(doc.GetUncommittedChanges(), Has.Count.EqualTo(2));

        await repository.SaveAsync(doc, doc.Version);

        Assert.That(doc.GetUncommittedChanges(), Is.Empty);
        Assert.That(doc.Version, Is.EqualTo(1));

        var reloaded = await repository.GetByIdAsync(id);
        Assert.That(reloaded.Id, Is.EqualTo(id));
        Assert.That(reloaded.Title, Is.EqualTo("Revised"));
        Assert.That(reloaded.Version, Is.EqualTo(1));
    }

    [Test]
    public void DomainError_NamedPopulatesNameAndFormattedMessage()
    {
        var error = DomainError.Named("invalid-state", "Document {0} is locked", 42);

        Assert.That(error.Name, Is.EqualTo("invalid-state"));
        Assert.That(error.Message, Is.EqualTo("Document 42 is locked"));
    }
}
