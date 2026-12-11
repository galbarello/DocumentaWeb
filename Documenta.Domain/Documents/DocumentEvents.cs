using Documenta.Infrastructure;

namespace Documenta.Domain.Documents;

public abstract class DocumentEvent : Event
{
    public Guid DocumentId { get; init; }
    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;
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

public sealed class DocumentPublishedEvent : DocumentEvent
{
    public override string ToString() => "Published document";
}

public sealed class DocumentArchivedEvent : DocumentEvent
{
    public override string ToString() => "Archived document";
}
