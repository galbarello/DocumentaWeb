using Bunit;
using Documenta.Domain.Documents;
using Documenta.Domain.ReadModels;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web;
using Documenta.Web.Components.Pages;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Documenta.Tests;

[TestFixture]
public class BlazorUiTests
{
    private static (BunitContext Context, InMemoryBus Bus, InMemoryDocumentReadStore ReadStore) CreateContext()
    {
        var ctx = new BunitContext();
        var bus = new InMemoryBus();
        var store = new InMemoryEventStore(bus);
        var readStore = new InMemoryDocumentReadStore();
        var projector = new DocumentReadModelProjector(readStore);
        projector.RegisterOn(bus);

        var repository = new Repository<DocumentAggregate>(store);
        var handlers = new DocumentCommandHandlers(repository);
        handlers.RegisterOn(bus);

        ctx.Services.AddSingleton<IBus>(bus);
        ctx.Services.AddSingleton<ISender>(bus);
        ctx.Services.AddSingleton<IPublisher>(bus);
        ctx.Services.AddSingleton<IEventStore>(store);
        ctx.Services.AddSingleton(readStore);
        ctx.Services.AddSingleton<IDocumentReadStore>(readStore);
        ctx.Services.AddSingleton(new DocumentTimeTravelService(store));
        ctx.Services.AddSingleton(new SampleDataSeeder(bus));
        ctx.Services.AddSingleton(new StorageRuntimeInfo("InMemory", false));

        return (ctx, bus, readStore);
    }

    [Test]
    public async Task HomePage_DisplaysSeededDocumentsAndFiltersByStatus()
    {
        var (ctx, bus, _) = CreateContext();
        using var _ = ctx;

        var draftId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        await bus.SendAsync(new CreateDocumentCommand(draftId, "Draft Guide", "WIP"));
        await bus.SendAsync(new CreateDocumentCommand(pubId, "Published Guide", "Ready"));
        await bus.SendAsync(new PublishDocumentCommand(pubId, expectedVersion: 0));

        var cut = ctx.Render<Home>();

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
}
