using Documenta.Infrastructure;

namespace Documenta.Domain.Documents;

public abstract class DocumentEvent : Event
{
    public Guid DocumentId { get; init; }
    public string TenantId { get; init; } = "acme-plant";
    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public string ActorId { get; init; } = ActorContext.System.ActorId;
    public string ActorDisplayName { get; init; } = ActorContext.System.DisplayName;
    public string? ChangeReason { get; init; }
}

public sealed class DocumentCreatedEvent : DocumentEvent
{
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;

    public override string ToString() => $"Created document '{Title}'";
}

public sealed class DocumentRenamedEvent : DocumentEvent
{
    public string Title { get; init; } = string.Empty;

    public override string ToString() => $"Renamed document to '{Title}'";
}

public sealed class DocumentContentUpdatedEvent : DocumentEvent
{
    public string Content { get; init; } = string.Empty;

    public override string ToString() => $"Updated content ({Content.Length} chars)";
}

public sealed class DocumentTagAddedEvent : DocumentEvent
{
    public string Tag { get; init; } = string.Empty;

    public override string ToString() => $"Added tag #{Tag}";
}

public sealed class DocumentTagRemovedEvent : DocumentEvent
{
    public string Tag { get; init; } = string.Empty;

    public override string ToString() => $"Removed tag #{Tag}";
}

public sealed class DocumentSubmittedForReviewEvent : DocumentEvent
{
    public int? ReviewCycleDays { get; init; }

    public override string ToString() =>
        ReviewCycleDays is > 0
            ? $"Submitted for review ({ReviewCycleDays}-day review cycle)"
            : "Submitted for review";
}

public sealed class DocumentChangesRequestedEvent : DocumentEvent
{
    public string Comment { get; init; } = string.Empty;

    public override string ToString() => $"Requested changes: {Comment}";
}

public sealed class DocumentPublishedEvent : DocumentEvent
{
    public bool WasFormalApproval { get; init; }
    public int? ReviewCycleDays { get; init; }
    public DateTimeOffset? NextReviewDueUtc { get; init; }

    public override string ToString() =>
        WasFormalApproval ? "Approved and published document" : "Published document";
}

public sealed class DocumentArchivedEvent : DocumentEvent
{
    public override string ToString() => "Archived document";
}

public sealed class DocumentRestoredEvent : DocumentEvent
{
    public int RestoredFromVersion { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public IReadOnlyList<string> Tags { get; init; } = [];

    public override string ToString() => $"Restored document from v{RestoredFromVersion}";
}
