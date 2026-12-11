using Documenta.Infrastructure;
using Documenta.Infrastructure.Domain;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class ApplicationServiceSpecTests : ApplicationServiceSpec
{
    private sealed class RenameCommand(Guid id, string title) : Command
    {
        public Guid Id { get; } = id;
        public string Title { get; } = title;
        public override string ToString() => $"Rename {Id} to '{Title}'";
    }

    private sealed class RenamedEvent(Guid id, string title) : Event
    {
        public Guid Id { get; } = id;
        public string Title { get; } = title;
        public override string ToString() => $"Renamed {Id} to '{Title}'";
    }

    private Guid _documentId;

    protected override void SetupServices()
    {
        _documentId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    }

    protected override Task<Event[]> ExecuteCommandAsync(Event[] store, Command command)
    {
        if (command is RenameCommand rename)
        {
            if (string.IsNullOrWhiteSpace(rename.Title))
            {
                throw DomainError.Named("empty-title", "Title is required.");
            }

            return Task.FromResult<Event[]>([new RenamedEvent(rename.Id, rename.Title)]);
        }

        return Task.FromResult(Array.Empty<Event>());
    }

    [Test]
    public async Task Renaming_document_emits_renamed_event()
    {
        GivenMessages();
        WhenMessage(new RenameCommand(_documentId, "Modernized"));
        await ExpectMessagesAsync(new RenamedEvent(_documentId, "Modernized"));
    }

    [Test]
    public async Task Renaming_document_with_blank_title_raises_domain_error()
    {
        GivenMessages();
        WhenMessage(new RenameCommand(_documentId, "   "));
        await ExpectErrorAsync("empty-title");
    }
}
