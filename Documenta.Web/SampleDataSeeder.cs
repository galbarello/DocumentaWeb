using Documenta.Domain.Documents;
using Documenta.Infrastructure.Bus;

namespace Documenta.Web;

public sealed class SampleDataSeeder(ISender sender)
{
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var archId = Guid.NewGuid();
        await sender.SendAsync(new CreateDocumentCommand(
            archId,
            "CQRS & Event Sourcing Architecture",
            """
            # DocumentaWeb Architecture

            Every change in **DocumentaWeb** is captured as an immutable domain event rather than mutating rows in place.

            ## Core Building Blocks
            - **Commands** express user intent (`CreateDocumentCommand`, `PublishDocumentCommand`)
            - **Aggregates** validate invariants and emit events (`DocumentAggregate`)
            - **Event Store** persists ordered event streams in MongoDB 8.0 or in-memory storage
            - **Projections** build fast read models and power live UI updates over SignalR

            Use the **Event Audit Inspector** on the right to inspect payloads or time-travel to earlier versions!
            """), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(archId, "architecture", 0), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(archId, "cqrs", 1), cancellationToken);
        await sender.SendAsync(new PublishDocumentCommand(archId, 2), cancellationToken);

        var runbookId = Guid.NewGuid();
        await sender.SendAsync(new CreateDocumentCommand(
            runbookId,
            "Docker Deployment Runbook",
            """
            # Production Deployment Checklist

            Run the hardened production Compose overlay:

            ```bash
            docker compose -f compose.yaml -f compose.prod.yaml up -d
            ```

            - Verify `/health/ready` returns `Healthy`
            - Confirm MongoDB unique `(AggregateId, Version)` index exists
            - Pin immutable release tags instead of `:latest`
            """), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(runbookId, "docker", 0), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(runbookId, "ops", 1), cancellationToken);

        var notesId = Guid.NewGuid();
        await sender.SendAsync(new CreateDocumentCommand(
            notesId,
            "Legacy .NET 4.0 Migration Notes",
            """
            # Historical Migration Log

            The original 2013 MonoDevelop / .NET 4.0 codebase has been archived in the `net40` branch and upgraded to **.NET 10 LTS** with Blazor Web App and `MongoDB.Driver` 3.x.
            """), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(notesId, "migration", 0), cancellationToken);
        await sender.SendAsync(new ArchiveDocumentCommand(notesId, 1), cancellationToken);
    }
}
