using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class InMemoryBusTests
{
    private sealed class RenameDocumentCommand(string title) : Command
    {
        public string Title { get; } = title;
    }

    private sealed class DocumentRenamedEvent(string title) : Event
    {
        public string Title { get; } = title;
    }

    [Test]
    public async Task SendAsync_DispatchesCommandToRegisteredHandler()
    {
        var bus = new InMemoryBus();
        string? received = null;

        bus.RegisterHandler<RenameDocumentCommand>((cmd, _) =>
        {
            received = cmd.Title;
            return Task.CompletedTask;
        });

        Command polymorphicCommand = new RenameDocumentCommand("Spec v2");
        await bus.SendAsync(polymorphicCommand);

        Assert.That(received, Is.EqualTo("Spec v2"));
    }

    [Test]
    public void SendAsync_ThrowsWhenNoHandlerRegistered()
    {
        var bus = new InMemoryBus();

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await bus.SendAsync(new RenameDocumentCommand("Orphan")));
    }

    [Test]
    public void SendAsync_ThrowsWhenMultipleHandlersRegistered()
    {
        var bus = new InMemoryBus();
        bus.RegisterHandler<RenameDocumentCommand>(_ => { });
        bus.RegisterHandler<RenameDocumentCommand>(_ => { });

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await bus.SendAsync(new RenameDocumentCommand("Duplicate")));
    }

    [Test]
    public async Task PublishAsync_InvokesAllSubscribedEventHandlers()
    {
        var bus = new InMemoryBus();
        var log = new List<string>();

        bus.RegisterHandler<DocumentRenamedEvent>(e => log.Add($"first:{e.Title}"));
        bus.RegisterHandler<DocumentRenamedEvent>((e, _) =>
        {
            log.Add($"second:{e.Title}");
            return Task.CompletedTask;
        });

        await bus.PublishAsync(new DocumentRenamedEvent("Updated"));

        Assert.That(log, Is.EqualTo(new[] { "first:Updated", "second:Updated" }));
    }
}
