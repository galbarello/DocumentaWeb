using Documenta.Infrastructure;

namespace Documenta.Domain.Documents;

public sealed class CreateDocumentCommand(
    Guid documentId,
    string title,
    string content = "",
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Title { get; } = title;
    public string Content { get; } = content;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Create document '{Title}'";
}

public sealed class RenameDocumentCommand(
    Guid documentId,
    string title,
    int expectedVersion,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Title { get; } = title;
    public int ExpectedVersion { get; } = expectedVersion;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Rename document {DocumentId} to '{Title}' (v{ExpectedVersion})";
}

public sealed class UpdateDocumentContentCommand(
    Guid documentId,
    string content,
    int expectedVersion,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Content { get; } = content;
    public int ExpectedVersion { get; } = expectedVersion;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Update content for {DocumentId} (v{ExpectedVersion})";
}

public sealed class AddDocumentTagCommand(
    Guid documentId,
    string tag,
    int expectedVersion,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Tag { get; } = tag;
    public int ExpectedVersion { get; } = expectedVersion;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Add tag #{Tag} to {DocumentId}";
}

public sealed class RemoveDocumentTagCommand(
    Guid documentId,
    string tag,
    int expectedVersion,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public string Tag { get; } = tag;
    public int ExpectedVersion { get; } = expectedVersion;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Remove tag #{Tag} from {DocumentId}";
}

public sealed class SubmitForReviewCommand(
    Guid documentId,
    int expectedVersion,
    int? reviewCycleDays = null,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public int ExpectedVersion { get; } = expectedVersion;
    public int? ReviewCycleDays { get; } = reviewCycleDays;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Submit document {DocumentId} for review";
}

public sealed class ApproveAndPublishCommand(
    Guid documentId,
    int expectedVersion,
    int? reviewCycleDays = null,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public int ExpectedVersion { get; } = expectedVersion;
    public int? ReviewCycleDays { get; } = reviewCycleDays;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Approve and publish document {DocumentId}";
}

public sealed class RequestChangesCommand(
    Guid documentId,
    int expectedVersion,
    string comment,
    ActorContext? actor = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public int ExpectedVersion { get; } = expectedVersion;
    public string Comment { get; } = comment;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;

    public override string ToString() => $"Request changes on document {DocumentId}";
}

public sealed class PublishDocumentCommand(
    Guid documentId,
    int expectedVersion,
    int? reviewCycleDays = null,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public int ExpectedVersion { get; } = expectedVersion;
    public int? ReviewCycleDays { get; } = reviewCycleDays;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Publish document {DocumentId}";
}

public sealed class ArchiveDocumentCommand(
    Guid documentId,
    int expectedVersion,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public int ExpectedVersion { get; } = expectedVersion;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Archive document {DocumentId}";
}

public sealed class RestoreDocumentVersionCommand(
    Guid documentId,
    int targetVersion,
    int expectedVersion,
    ActorContext? actor = null,
    string? changeReason = null) : Command
{
    public Guid DocumentId { get; } = documentId;
    public int TargetVersion { get; } = targetVersion;
    public int ExpectedVersion { get; } = expectedVersion;
    public ActorContext Actor { get; } = actor ?? ActorContext.System;
    public string? ChangeReason { get; } = changeReason;

    public override string ToString() => $"Restore document {DocumentId} to v{TargetVersion}";
}
