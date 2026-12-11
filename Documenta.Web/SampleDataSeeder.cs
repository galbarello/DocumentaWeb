using Documenta.Domain.Documents;
using Documenta.Infrastructure.Bus;

namespace Documenta.Web;

public sealed class SampleDataSeeder(ISender sender)
{
    private static readonly ActorContext AliceEditor = new("alice", "Alice Chen", DocumentRole.Editor);
    private static readonly ActorContext BobApprover = new("bob", "Bob Martinez", DocumentRole.Approver);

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
            - **Commands** express user intent (`CreateDocumentCommand`, `ApproveAndPublishCommand`)
            - **Aggregates** validate invariants and emit SHA-256 hash-chained events (`DocumentAggregate`)
            - **Event Store** persists ordered event streams in MongoDB 8.0 or in-memory storage
            - **Projections** build fast read models and power live UI updates over SignalR

            Use the **Event Audit Inspector** on the right to inspect payloads, compare versions, or time-travel!
            """,
            AliceEditor,
            "Initial architecture specification"), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(archId, "architecture", 0, AliceEditor), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(archId, "cqrs", 1, AliceEditor), cancellationToken);
        await sender.SendAsync(new SubmitForReviewCommand(archId, 2, reviewCycleDays: 90, AliceEditor, "Ready for architecture board sign-off"), cancellationToken);
        await sender.SendAsync(new ApproveAndPublishCommand(archId, 3, reviewCycleDays: 90, BobApprover, "Verified four-eyes review"), cancellationToken);

        var policyId = Guid.NewGuid();
        await sender.SendAsync(new CreateDocumentCommand(
            policyId,
            "ISO 27001 Access Control Policy",
            """
            # Access Control Policy (Clause 7.5)

            All production document lifecycle transitions enforce Role-Based Access Control (RBAC):

            - **Viewer / Auditor:** Read-only access + SHA-256 audit chain verification
            - **Editor:** Author drafts, manage tags, restore snapshots, submit for review
            - **Approver:** Four-eyes approval (`Approve & Publish`), request changes, archive

            *Pending formal approval from an independent Approver.*
            """,
            AliceEditor,
            "Drafted quarterly security policy"), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(policyId, "iso27001", 0, AliceEditor), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(policyId, "security", 1, AliceEditor), cancellationToken);
        await sender.SendAsync(new SubmitForReviewCommand(policyId, 2, reviewCycleDays: 180, AliceEditor, "Submitted for Approver sign-off"), cancellationToken);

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
            - Run `docker compose --profile tools run --rm console verify-chain`
            - Pin immutable release tags instead of `:latest`
            """,
            AliceEditor,
            "Drafted production runbook"), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(runbookId, "docker", 0, AliceEditor), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(runbookId, "ops", 1, AliceEditor), cancellationToken);

        var notesId = Guid.NewGuid();
        await sender.SendAsync(new CreateDocumentCommand(
            notesId,
            "Legacy .NET 4.0 Migration Notes",
            """
            # Historical Migration Log

            The original 2013 MonoDevelop / .NET 4.0 codebase has been archived in the `net40` branch and upgraded to **.NET 10 LTS** with Blazor Web App and `MongoDB.Driver` 3.x.
            """,
            AliceEditor,
            "Recorded historical migration notes"), cancellationToken);
        await sender.SendAsync(new AddDocumentTagCommand(notesId, "migration", 0, AliceEditor), cancellationToken);
        await sender.SendAsync(new ArchiveDocumentCommand(notesId, 1, BobApprover, "Archived after migration completed"), cancellationToken);
    }
}
