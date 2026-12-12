using System.Text.Json;
using Documenta.Domain.Documents;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Storage;

namespace Documenta.Domain.ReadModels;

public sealed record DocumentView(
    Guid Id,
    string Title,
    string Content,
    DocumentStatus Status,
    IReadOnlyList<string> Tags,
    int Version,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string LastModifiedBy = "System",
    string? SubmittedByActorId = null,
    string? SubmittedByDisplayName = null,
    string? LastReviewComment = null,
    int? ReviewCycleDays = null,
    DateTimeOffset? NextReviewDueUtc = null,
    string TenantId = "acme-plant")
{
    public bool IsReviewOverdue(DateTimeOffset? asOfUtc = null) =>
        Status == DocumentStatus.Published
        && NextReviewDueUtc is not null
        && NextReviewDueUtc.Value <= (asOfUtc ?? DateTimeOffset.UtcNow);
}

public sealed record AuditEventRecord(
    Guid AggregateId,
    int Version,
    string EventType,
    string Summary,
    string PayloadJson,
    DateTimeOffset OccurredAtUtc,
    string ActorId = "system",
    string ActorDisplayName = "System",
    string? ChangeReason = null,
    string TenantId = "acme-plant");

public sealed record WorkspaceStats(
    int TotalDocuments,
    int DraftCount,
    int PublishedCount,
    int ArchivedCount,
    int TotalEvents,
    int InReviewCount = 0,
    int OverdueReviewCount = 0);

public interface IDocumentReadStore
{
    event Action? Changed;

    IReadOnlyList<DocumentView> GetAllDocuments();
    DocumentView? GetDocument(Guid id);
    IReadOnlyList<AuditEventRecord> GetAllAuditEvents();
    IReadOnlyList<AuditEventRecord> GetAuditEventsForDocument(Guid documentId);
    IReadOnlyList<string> GetAllTags();
    WorkspaceStats GetStats();
}

public sealed class InMemoryDocumentReadStore : IDocumentReadStore
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, DocumentState> _documents = [];
    private readonly List<AuditEventRecord> _auditLog = [];

    public event Action? Changed;

    private sealed class DocumentState
    {
        public Guid Id { get; init; }
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public DocumentStatus Status { get; set; }
        public HashSet<string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Version { get; set; }
        public DateTimeOffset CreatedAtUtc { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }
        public string LastModifiedBy { get; set; } = ActorContext.System.DisplayName;
        public string? SubmittedByActorId { get; set; }
        public string? SubmittedByDisplayName { get; set; }
        public string? LastReviewComment { get; set; }
        public int? ReviewCycleDays { get; set; }
        public DateTimeOffset? NextReviewDueUtc { get; set; }
        public string TenantId { get; set; } = "acme-plant";

        public DocumentView ToView() =>
            new(
                Id,
                Title,
                Content,
                Status,
                Tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
                Version,
                CreatedAtUtc,
                UpdatedAtUtc,
                LastModifiedBy,
                SubmittedByActorId,
                SubmittedByDisplayName,
                LastReviewComment,
                ReviewCycleDays,
                NextReviewDueUtc,
                TenantId);
    }

    public void Reset()
    {
        lock (_lock)
        {
            _documents.Clear();
            _auditLog.Clear();
        }

        Changed?.Invoke();
    }

    public void Apply(DocumentEvent @event, bool notify = true)
    {
        ArgumentNullException.ThrowIfNull(@event);

        lock (_lock)
        {
            ApplyCore(@event);
        }

        if (notify)
        {
            Changed?.Invoke();
        }
    }

    public void Rebuild(IEnumerable<StoredEventEnvelope> envelopes)
    {
        ArgumentNullException.ThrowIfNull(envelopes);

        lock (_lock)
        {
            _documents.Clear();
            _auditLog.Clear();

            foreach (var envelope in envelopes)
            {
                if (envelope.Event is DocumentEvent docEvent)
                {
                    ApplyCore(docEvent);
                }
            }
        }

        Changed?.Invoke();
    }

    private void ApplyCore(DocumentEvent @event)
    {
        var payload = JsonSerializer.Serialize(@event, @event.GetType(), PrettyJsonOptions);
        _auditLog.Add(new AuditEventRecord(
            @event.DocumentId,
            @event.Version,
            @event.GetType().Name,
            @event.ToString() ?? @event.GetType().Name,
            payload,
            @event.OccurredAtUtc,
            @event.ActorId,
            @event.ActorDisplayName,
            @event.ChangeReason,
            @event.TenantId));

        switch (@event)
        {
            case DocumentCreatedEvent created:
                _documents[created.DocumentId] = new DocumentState
                {
                    Id = created.DocumentId,
                    Title = created.Title,
                    Content = created.Content,
                    Status = DocumentStatus.Draft,
                    Version = created.Version,
                    CreatedAtUtc = created.OccurredAtUtc,
                    UpdatedAtUtc = created.OccurredAtUtc,
                    LastModifiedBy = created.ActorDisplayName,
                    TenantId = created.TenantId
                };
                break;

            case DocumentRenamedEvent renamed when _documents.TryGetValue(renamed.DocumentId, out var state):
                state.Title = renamed.Title;
                state.Version = renamed.Version;
                state.UpdatedAtUtc = renamed.OccurredAtUtc;
                state.LastModifiedBy = renamed.ActorDisplayName;
                break;

            case DocumentContentUpdatedEvent updated when _documents.TryGetValue(updated.DocumentId, out var state):
                state.Content = updated.Content;
                state.Version = updated.Version;
                state.UpdatedAtUtc = updated.OccurredAtUtc;
                state.LastModifiedBy = updated.ActorDisplayName;
                break;

            case DocumentTagAddedEvent added when _documents.TryGetValue(added.DocumentId, out var state):
                state.Tags.Add(added.Tag);
                state.Version = added.Version;
                state.UpdatedAtUtc = added.OccurredAtUtc;
                state.LastModifiedBy = added.ActorDisplayName;
                break;

            case DocumentTagRemovedEvent removed when _documents.TryGetValue(removed.DocumentId, out var state):
                state.Tags.Remove(removed.Tag);
                state.Version = removed.Version;
                state.UpdatedAtUtc = removed.OccurredAtUtc;
                state.LastModifiedBy = removed.ActorDisplayName;
                break;

            case DocumentSubmittedForReviewEvent submitted when _documents.TryGetValue(submitted.DocumentId, out var state):
                state.Status = DocumentStatus.InReview;
                state.SubmittedByActorId = submitted.ActorId;
                state.SubmittedByDisplayName = submitted.ActorDisplayName;
                state.LastReviewComment = null;
                if (submitted.ReviewCycleDays is > 0)
                {
                    state.ReviewCycleDays = submitted.ReviewCycleDays;
                }
                state.Version = submitted.Version;
                state.UpdatedAtUtc = submitted.OccurredAtUtc;
                state.LastModifiedBy = submitted.ActorDisplayName;
                break;

            case DocumentChangesRequestedEvent changesRequested when _documents.TryGetValue(changesRequested.DocumentId, out var state):
                state.Status = DocumentStatus.Draft;
                state.LastReviewComment = changesRequested.Comment;
                state.SubmittedByActorId = null;
                state.SubmittedByDisplayName = null;
                state.Version = changesRequested.Version;
                state.UpdatedAtUtc = changesRequested.OccurredAtUtc;
                state.LastModifiedBy = changesRequested.ActorDisplayName;
                break;

            case DocumentPublishedEvent published when _documents.TryGetValue(published.DocumentId, out var state):
                state.Status = DocumentStatus.Published;
                state.SubmittedByActorId = null;
                state.SubmittedByDisplayName = null;
                state.LastReviewComment = null;
                if (published.ReviewCycleDays is > 0)
                {
                    state.ReviewCycleDays = published.ReviewCycleDays;
                }
                state.NextReviewDueUtc = published.NextReviewDueUtc;
                state.Version = published.Version;
                state.UpdatedAtUtc = published.OccurredAtUtc;
                state.LastModifiedBy = published.ActorDisplayName;
                break;

            case DocumentArchivedEvent archived when _documents.TryGetValue(archived.DocumentId, out var state):
                state.Status = DocumentStatus.Archived;
                state.SubmittedByActorId = null;
                state.SubmittedByDisplayName = null;
                state.Version = archived.Version;
                state.UpdatedAtUtc = archived.OccurredAtUtc;
                state.LastModifiedBy = archived.ActorDisplayName;
                break;

            case DocumentRestoredEvent restored when _documents.TryGetValue(restored.DocumentId, out var state):
                state.Title = restored.Title;
                state.Content = restored.Content;
                state.Tags.Clear();
                foreach (var tag in restored.Tags)
                {
                    state.Tags.Add(tag);
                }
                state.Status = DocumentStatus.Draft;
                state.SubmittedByActorId = null;
                state.SubmittedByDisplayName = null;
                state.LastReviewComment = null;
                state.Version = restored.Version;
                state.UpdatedAtUtc = restored.OccurredAtUtc;
                state.LastModifiedBy = restored.ActorDisplayName;
                break;
        }
    }

    public IReadOnlyList<DocumentView> GetAllDocuments()
    {
        lock (_lock)
        {
            return _documents.Values
                .OrderByDescending(d => d.UpdatedAtUtc)
                .Select(d => d.ToView())
                .ToList();
        }
    }

    public DocumentView? GetDocument(Guid id)
    {
        lock (_lock)
        {
            return _documents.TryGetValue(id, out var state) ? state.ToView() : null;
        }
    }

    public IReadOnlyList<AuditEventRecord> GetAllAuditEvents()
    {
        lock (_lock)
        {
            return _auditLog.AsEnumerable().Reverse().ToList();
        }
    }

    public IReadOnlyList<AuditEventRecord> GetAuditEventsForDocument(Guid documentId)
    {
        lock (_lock)
        {
            return _auditLog
                .Where(e => e.AggregateId == documentId)
                .OrderBy(e => e.Version)
                .ToList();
        }
    }

    public IReadOnlyList<string> GetAllTags()
    {
        lock (_lock)
        {
            return _documents.Values
                .SelectMany(d => d.Tags)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public WorkspaceStats GetStats()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            var docs = _documents.Values;
            return new WorkspaceStats(
                TotalDocuments: docs.Count,
                DraftCount: docs.Count(d => d.Status == DocumentStatus.Draft),
                PublishedCount: docs.Count(d => d.Status == DocumentStatus.Published),
                ArchivedCount: docs.Count(d => d.Status == DocumentStatus.Archived),
                TotalEvents: _auditLog.Count,
                InReviewCount: docs.Count(d => d.Status == DocumentStatus.InReview),
                OverdueReviewCount: docs.Count(d =>
                    d.Status == DocumentStatus.Published
                    && d.NextReviewDueUtc is not null
                    && d.NextReviewDueUtc.Value <= now));
        }
    }
}

public sealed class DocumentReadModelProjector(InMemoryDocumentReadStore readStore)
{
    private readonly InMemoryDocumentReadStore _readStore = readStore ?? throw new ArgumentNullException(nameof(readStore));

    public void RegisterOn(IBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        bus.RegisterHandler<DocumentCreatedEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentRenamedEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentContentUpdatedEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentTagAddedEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentTagRemovedEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentSubmittedForReviewEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentChangesRequestedEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentPublishedEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentArchivedEvent>(e => _readStore.Apply(e));
        bus.RegisterHandler<DocumentRestoredEvent>(e => _readStore.Apply(e));
    }

    public async Task RebuildFromStoreAsync(IEventStore eventStore, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventStore);
        var allEvents = await eventStore.GetAllEventsAsync(cancellationToken).ConfigureAwait(false);
        _readStore.Rebuild(allEvents);
    }
}
