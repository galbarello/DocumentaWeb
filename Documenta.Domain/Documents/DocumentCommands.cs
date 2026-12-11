using Documenta.Infrastructure;

namespace Documenta.Domain.Documents;

public sealed class CreateDocumentCommand(Guid documentId, string title, string content = "") : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Title { get; } = title;
    public string Content { get; } = content;

    public override string ToString() => $"Create document '{Title}'";
}

public sealed class RenameDocumentCommand(Guid documentId, string title, int expectedVersion) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Title { get; } = title;
    public int ExpectedVersion { get; } = expectedVersion;

    public override string ToString() => $"Rename document {DocumentId} to '{Title}' (v{ExpectedVersion})";
}

public sealed class UpdateDocumentContentCommand(Guid documentId, string content, int expectedVersion) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Content { get; } = content;
    public int ExpectedVersion { get; } = expectedVersion;

    public override string ToString() => $"Update content for {DocumentId} (v{ExpectedVersion})";
}

public sealed class AddDocumentTagCommand(Guid documentId, string tag, int expectedVersion) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Tag { get; } = tag;
    public int ExpectedVersion { get; } = expectedVersion;

    public override string ToString() => $"Add tag #{Tag} to {DocumentId}";
}

public sealed class RemoveDocumentTagCommand(Guid documentId, string tag, int expectedVersion) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Tag { get; } = tag;
    public int ExpectedVersion { get; } = expectedVersion;

    public override string ToString() => $"Remove tag #{Tag} from {DocumentId}";
}

public sealed class PublishDocumentCommand(Guid documentId, int expectedVersion) : Command
{
    public Guid DocumentId { get; } = documentId;
    public int ExpectedVersion { get; } = expectedVersion;

    public override string ToString() => $"Publish document {DocumentId}";
}

public sealed class ArchiveDocumentCommand(Guid documentId, int expectedVersion) : Command
{
    public Guid DocumentId { get; } = documentId;
    public int ExpectedVersion { get; } = expectedVersion;

    public override string ToString() => $"Archive document {DocumentId}";
}
