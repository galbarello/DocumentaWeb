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
    public string LastModifiedBy { get; private set; } = ActorContext.System.DisplayName;
    public string? SubmittedByActorId { get; private set; }
    public string? SubmittedByDisplayName { get; private set; }
    public string? LastReviewComment { get; private set; }
    public int? ReviewCycleDays { get; private set; }
    public DateTimeOffset? NextReviewDueUtc { get; private set; }

    public DocumentAggregate()
    {
    }

    public static DocumentAggregate Create(
        Guid id,
        string title,
        string content,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        if (id == Guid.Empty)
        {
            throw DomainError.Named("empty-id", "Document ID cannot be empty.");
        }

        var trimmedTitle = ValidateTitle(title);
        var effectiveActor = actor ?? ActorContext.System;
        var aggregate = new DocumentAggregate();
        aggregate.ApplyChange(new DocumentCreatedEvent
        {
            DocumentId = id,
            Title = trimmedTitle,
            Content = content ?? string.Empty,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
        return aggregate;
    }

    public void Rename(
        string title,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        EnsureEditable();
        var trimmedTitle = ValidateTitle(title);

        if (string.Equals(Title, trimmedTitle, StringComparison.Ordinal))
        {
            return;
        }

        var effectiveActor = actor ?? ActorContext.System;
        ApplyChange(new DocumentRenamedEvent
        {
            DocumentId = _id,
            Title = trimmedTitle,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
    }

    public void UpdateContent(
        string content,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        EnsureEditable();
        var normalized = content ?? string.Empty;

        if (string.Equals(Content, normalized, StringComparison.Ordinal))
        {
            return;
        }

        var effectiveActor = actor ?? ActorContext.System;
        ApplyChange(new DocumentContentUpdatedEvent
        {
            DocumentId = _id,
            Content = normalized,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
    }

    public void AddTag(
        string tag,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        EnsureEditable();
        var normalized = NormalizeTag(tag);

        if (_tags.Contains(normalized))
        {
            throw DomainError.Named("duplicate-tag", "Tag '{0}' already exists on this document.", normalized);
        }

        var effectiveActor = actor ?? ActorContext.System;
        ApplyChange(new DocumentTagAddedEvent
        {
            DocumentId = _id,
            Tag = normalized,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
    }

    public void RemoveTag(
        string tag,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        EnsureEditable();
        var normalized = NormalizeTag(tag);

        if (!_tags.Contains(normalized))
        {
            throw DomainError.Named("tag-not-found", "Tag '{0}' does not exist on this document.", normalized);
        }

        var effectiveActor = actor ?? ActorContext.System;
        ApplyChange(new DocumentTagRemovedEvent
        {
            DocumentId = _id,
            Tag = normalized,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
    }

    public void SubmitForReview(
        int? reviewCycleDays = null,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        EnsureNotArchived();

        if (Status == DocumentStatus.InReview)
        {
            throw DomainError.Named("already-in-review", "Document '{0}' is already pending review.", Title);
        }

        if (Status == DocumentStatus.Published)
        {
            throw DomainError.Named("already-published", "Document '{0}' is already published.", Title);
        }

        ValidateReviewCycle(reviewCycleDays);

        var effectiveActor = actor ?? ActorContext.System;
        ApplyChange(new DocumentSubmittedForReviewEvent
        {
            DocumentId = _id,
            ReviewCycleDays = reviewCycleDays ?? ReviewCycleDays,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
    }

    public void ApproveAndPublish(
        int? reviewCycleDays = null,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null,
        bool enforceFourEyes = true)
    {
        EnsureNotArchived();

        if (Status != DocumentStatus.InReview)
        {
            throw DomainError.Named("not-in-review", "Document '{0}' must be in review before approval.", Title);
        }

        ValidateReviewCycle(reviewCycleDays);

        var effectiveActor = actor ?? ActorContext.System;
        if (enforceFourEyes
            && !string.IsNullOrWhiteSpace(SubmittedByActorId)
            && string.Equals(SubmittedByActorId, effectiveActor.ActorId, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainError.Named(
                "four-eyes-violation",
                "Four-eyes rule violation: '{0}' submitted this document for review and cannot self-approve it.",
                effectiveActor.DisplayName);
        }

        var now = timestampUtc ?? DateTimeOffset.UtcNow;
        var effectiveCycle = reviewCycleDays ?? ReviewCycleDays;
        DateTimeOffset? nextDue = effectiveCycle is > 0 ? now.AddDays(effectiveCycle.Value) : null;

        ApplyChange(new DocumentPublishedEvent
        {
            DocumentId = _id,
            WasFormalApproval = true,
            ReviewCycleDays = effectiveCycle,
            NextReviewDueUtc = nextDue,
            OccurredAtUtc = now,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
    }

    public void RequestChanges(
        string comment,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null)
    {
        EnsureNotArchived();

        if (Status != DocumentStatus.InReview)
        {
            throw DomainError.Named("not-in-review", "Changes can only be requested on documents pending review.");
        }

        if (string.IsNullOrWhiteSpace(comment))
        {
            throw DomainError.Named("empty-review-comment", "A review comment is required when requesting changes.");
        }

        var effectiveActor = actor ?? ActorContext.System;
        ApplyChange(new DocumentChangesRequestedEvent
        {
            DocumentId = _id,
            Comment = comment.Trim(),
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = comment.Trim()
        });
    }

    public void Publish(
        DateTimeOffset? timestampUtc = null,
        int? reviewCycleDays = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        EnsureNotArchived();
        ValidateReviewCycle(reviewCycleDays);

        if (Status == DocumentStatus.Published)
        {
            throw DomainError.Named("already-published", "Document '{0}' is already published.", Title);
        }

        var now = timestampUtc ?? DateTimeOffset.UtcNow;
        var effectiveCycle = reviewCycleDays ?? ReviewCycleDays;
        DateTimeOffset? nextDue = effectiveCycle is > 0 ? now.AddDays(effectiveCycle.Value) : null;
        var effectiveActor = actor ?? ActorContext.System;

        ApplyChange(new DocumentPublishedEvent
        {
            DocumentId = _id,
            WasFormalApproval = false,
            ReviewCycleDays = effectiveCycle,
            NextReviewDueUtc = nextDue,
            OccurredAtUtc = now,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
    }

    public void Archive(
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        if (Status == DocumentStatus.Archived)
        {
            throw DomainError.Named("already-archived", "Document '{0}' is already archived.", Title);
        }

        var effectiveActor = actor ?? ActorContext.System;
        ApplyChange(new DocumentArchivedEvent
        {
            DocumentId = _id,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason)
        });
    }

    public void RestoreFromSnapshot(
        int sourceVersion,
        string title,
        string content,
        IEnumerable<string> tags,
        DateTimeOffset? timestampUtc = null,
        ActorContext? actor = null,
        string? changeReason = null)
    {
        EnsureEditable();

        if (sourceVersion < 0 || sourceVersion > Version)
        {
            throw DomainError.Named("invalid-restore-version", "Cannot restore version v{0}; current version is v{1}.", sourceVersion, Version);
        }

        var trimmedTitle = ValidateTitle(title);
        var normalizedTags = tags
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(NormalizeTag)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var effectiveActor = actor ?? ActorContext.System;
        ApplyChange(new DocumentRestoredEvent
        {
            DocumentId = _id,
            RestoredFromVersion = sourceVersion,
            Title = trimmedTitle,
            Content = content ?? string.Empty,
            Tags = normalizedTags,
            OccurredAtUtc = timestampUtc ?? DateTimeOffset.UtcNow,
            ActorId = effectiveActor.ActorId,
            ActorDisplayName = effectiveActor.DisplayName,
            ChangeReason = NormalizeReason(changeReason) ?? $"Restored from v{sourceVersion}"
        });
    }

    private void EnsureNotArchived()
    {
        if (Status == DocumentStatus.Archived)
        {
            throw DomainError.Named("document-archived", "Archived documents cannot be modified.");
        }
    }

    private void EnsureEditable()
    {
        EnsureNotArchived();
        if (Status == DocumentStatus.InReview)
        {
            throw DomainError.Named("document-in-review", "Documents under review are locked until approved or changes are requested.");
        }
    }

    private static void ValidateReviewCycle(int? reviewCycleDays)
    {
        if (reviewCycleDays is <= 0)
        {
            throw DomainError.Named("invalid-review-cycle", "Review cycle days must be a positive integer.");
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

    private static string? NormalizeReason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

    private void Apply(DocumentCreatedEvent e)
    {
        _id = e.DocumentId;
        Title = e.Title;
        Content = e.Content;
        Status = DocumentStatus.Draft;
        CreatedAtUtc = e.OccurredAtUtc;
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentRenamedEvent e)
    {
        Title = e.Title;
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentContentUpdatedEvent e)
    {
        Content = e.Content;
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentTagAddedEvent e)
    {
        _tags.Add(e.Tag);
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentTagRemovedEvent e)
    {
        _tags.Remove(e.Tag);
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentSubmittedForReviewEvent e)
    {
        Status = DocumentStatus.InReview;
        SubmittedByActorId = e.ActorId;
        SubmittedByDisplayName = e.ActorDisplayName;
        LastReviewComment = null;
        if (e.ReviewCycleDays is > 0)
        {
            ReviewCycleDays = e.ReviewCycleDays;
        }
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentChangesRequestedEvent e)
    {
        Status = DocumentStatus.Draft;
        LastReviewComment = e.Comment;
        SubmittedByActorId = null;
        SubmittedByDisplayName = null;
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentPublishedEvent e)
    {
        Status = DocumentStatus.Published;
        SubmittedByActorId = null;
        SubmittedByDisplayName = null;
        LastReviewComment = null;
        if (e.ReviewCycleDays is > 0)
        {
            ReviewCycleDays = e.ReviewCycleDays;
        }
        NextReviewDueUtc = e.NextReviewDueUtc;
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentArchivedEvent e)
    {
        Status = DocumentStatus.Archived;
        SubmittedByActorId = null;
        SubmittedByDisplayName = null;
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }

    private void Apply(DocumentRestoredEvent e)
    {
        Title = e.Title;
        Content = e.Content;
        _tags.Clear();
        foreach (var tag in e.Tags)
        {
            _tags.Add(tag);
        }
        Status = DocumentStatus.Draft;
        SubmittedByActorId = null;
        SubmittedByDisplayName = null;
        LastReviewComment = null;
        UpdatedAtUtc = e.OccurredAtUtc;
        LastModifiedBy = e.ActorDisplayName;
    }
}
