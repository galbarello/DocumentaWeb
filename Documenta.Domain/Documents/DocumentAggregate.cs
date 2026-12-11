using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.Documents;

public sealed class DocumentAggregate : AggregateRoot
{
    private Guid _id;
    private readonly HashSet<string> _tags = new(StringComparer.OrdinalIgnoreCase);

    public override Guid Id => _id;
    public string Title { get; private set; } = string.Empty;
    public string Content { get; private set; } = string.Empty;
    public DocumentStatus Status { get; private set; } = DocumentStatus.Draft;
    public IReadOnlyCollection<string> Tags => _tags;
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public DocumentAggregate()
    {
    }

    public static DocumentAggregate Create(Guid id, string title, string content, DateTimeOffset? timestampUtc = null)
    {
        if (id == Guid.Empty)
        {
            throw DomainError.Named("empty-id", "Document ID cannot be empty.");
        }

        var trimmedTitle = ValidateTitle(title);
        var aggregate = new DocumentAggregate();
        aggregate.ApplyChange(new DocumentCreatedEvent
        {
            DocumentId = id,
            Title = trimmedTitle,
            Content = content ?? string.Empty,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow
        });
        return aggregate;
    }

    public void Rename(string title, DateTimeOffset? timestampUtc = null)
    {
        EnsureNotArchived();
        var trimmedTitle = ValidateTitle(title);

        if (string.Equals(Title, trimmedTitle, StringComparison.Ordinal))
        {
            return;
        }

        ApplyChange(new DocumentRenamedEvent
        {
            DocumentId = _id,
            Title = trimmedTitle,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow
        });
    }

    public void UpdateContent(string content, DateTimeOffset? timestampUtc = null)
    {
        EnsureNotArchived();
        var normalized = content ?? string.Empty;

        if (string.Equals(Content, normalized, StringComparison.Ordinal))
        {
            return;
        }

        ApplyChange(new DocumentContentUpdatedEvent
        {
            DocumentId = _id,
            Content = normalized,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow
        });
    }

    public void AddTag(string tag, DateTimeOffset? timestampUtc = null)
    {
        EnsureNotArchived();
        var normalized = NormalizeTag(tag);

        if (_tags.Contains(normalized))
        {
            throw DomainError.Named("duplicate-tag", "Tag '{0}' already exists on this document.", normalized);
        }

        ApplyChange(new DocumentTagAddedEvent
        {
            DocumentId = _id,
            Tag = normalized,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow
        });
    }

    public void RemoveTag(string tag, DateTimeOffset? timestampUtc = null)
    {
        EnsureNotArchived();
        var normalized = NormalizeTag(tag);

        if (!_tags.Contains(normalized))
        {
            throw DomainError.Named("tag-not-found", "Tag '{0}' does not exist on this document.", normalized);
        }

        ApplyChange(new DocumentTagRemovedEvent
        {
            DocumentId = _id,
            Tag = normalized,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow
        });
    }

    public void Publish(DateTimeOffset? timestampUtc = null)
    {
        EnsureNotArchived();

        if (Status == DocumentStatus.Published)
        {
            throw DomainError.Named("already-published", "Document '{0}' is already published.", Title);
        }

        ApplyChange(new DocumentPublishedEvent
        {
            DocumentId = _id,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow
        });
    }

    public void Archive(DateTimeOffset? timestampUtc = null)
    {
        if (Status == DocumentStatus.Archived)
        {
            throw DomainError.Named("already-archived", "Document '{0}' is already archived.", Title);
        }

        ApplyChange(new DocumentArchivedEvent
        {
            DocumentId = _id,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow
        });
    }

    private void EnsureNotArchived()
    {
        if (Status == DocumentStatus.Archived)
        {
            throw DomainError.Named("document-archived", "Archived documents cannot be modified.");
        }
    }

    private static string ValidateTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw DomainError.Named("empty-title", "Document title cannot be empty.");
        }

        return title.Trim();
    }

    private static string NormalizeTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            throw DomainError.Named("empty-tag", "Tag cannot be empty.");
        }

        return tag.Trim().TrimStart('#').ToLowerInvariant();
    }

    private void Apply(DocumentCreatedEvent e)
    {
        _id = e.DocumentId;
        Title = e.Title;
        Content = e.Content;
        Status = DocumentStatus.Draft;
        CreatedAtUtc = e.OccurredAtUtc;
        UpdatedAtUtc = e.OccurredAtUtc;
    }

    private void Apply(DocumentRenamedEvent e)
    {
        Title = e.Title;
        UpdatedAtUtc = e.OccurredAtUtc;
    }

    private void Apply(DocumentContentUpdatedEvent e)
    {
        Content = e.Content;
        UpdatedAtUtc = e.OccurredAtUtc;
    }

    private void Apply(DocumentTagAddedEvent e)
    {
        _tags.Add(e.Tag);
        UpdatedAtUtc = e.OccurredAtUtc;
    }

    private void Apply(DocumentTagRemovedEvent e)
    {
        _tags.Remove(e.Tag);
        UpdatedAtUtc = e.OccurredAtUtc;
    }

    private void Apply(DocumentPublishedEvent e)
    {
        Status = DocumentStatus.Published;
        UpdatedAtUtc = e.OccurredAtUtc;
    }

    private void Apply(DocumentArchivedEvent e)
    {
        Status = DocumentStatus.Archived;
        UpdatedAtUtc = e.OccurredAtUtc;
    }
}
