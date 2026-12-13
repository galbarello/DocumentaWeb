using System.Globalization;
using System.Text.Json;
using Documenta.Domain.Documents;
using Documenta.Domain.GatePass;
using Documenta.Domain.ReadModels;
using Documenta.Domain.Tenancy;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;
using Documenta.Infrastructure.Storage;
using Documenta.Web.Ai;
using Documenta.Web.Auth;
using Documenta.Web.Localization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Documenta.Web.Components.Pages;

public partial class DocumentDetail
{
    [Parameter] public Guid Id { get; set; }

    private enum EditorTab
    {
        Write,
        Preview,
        Compare
    }

    private DocumentView? _document;
    private IReadOnlyList<AuditEventRecord> _events = [];
    private DocumentSnapshot? _snapshot;
    private DocumentVersionDiff? _currentDiff;
    private readonly HashSet<int> _expandedVersions = [];

    private EditorTab _activeTab = EditorTab.Write;
    private string _editTitle = string.Empty;
    private string _editContent = string.Empty;
    private string _changeReason = string.Empty;
    private string _reviewComment = string.Empty;
    private int _reviewCycleDays = 90;
    private string _newTag = string.Empty;
    private int _diffFromVersion;
    private int _diffToVersion;
    private bool _isBusy;
    private bool _hadConcurrencyConflict;
    private string? _errorMessage;
    private string? _successMessage;

    protected override async Task OnInitializedAsync()
    {
        await ActorService.RefreshAsync();
        ReadStore.Changed += OnReadStoreChanged;
    }

    protected override void OnParametersSet()
    {
        _snapshot = null;
        _currentDiff = null;
        LoadFromReadStore(syncEditorFields: true);
    }

    private void LoadFromReadStore(bool syncEditorFields)
    {
        _document = ReadStore.GetDocument(Id);
        _events = ReadStore.GetAuditEventsForDocument(Id);

        if (_document is not null && syncEditorFields)
        {
            _editTitle = _document.Title;
            _editContent = _document.Content;
            _reviewCycleDays = _document.ReviewCycleDays ?? 90;
            _diffFromVersion = 0;
            _diffToVersion = _document.Version;
        }
    }

    private void OnReadStoreChanged()
    {
        var previousVersion = _document?.Version;
        LoadFromReadStore(syncEditorFields: false);
        if (_document is not null && previousVersion is null)
        {
            _editTitle = _document.Title;
            _editContent = _document.Content;
        }

        _ = InvokeAsync(StateHasChanged);
    }

    private void ReloadLatest()
    {
        _errorMessage = null;
        _hadConcurrencyConflict = false;
        LoadFromReadStore(syncEditorFields: true);
    }

    private async Task ExecuteAsync(Func<DocumentView, ActorContext, Task> action, string successMessage, bool syncEditorAfter = true)
    {
        if (_document is null)
        {
            return;
        }

        _errorMessage = null;
        _successMessage = null;
        _hadConcurrencyConflict = false;
        _isBusy = true;

        try
        {
            var actor = await ActorService.RefreshAsync();
            await action(_document, actor);
            LoadFromReadStore(syncEditorFields: syncEditorAfter);
            _changeReason = string.Empty;
            _successMessage = successMessage;
        }
        catch (DomainError ex)
        {
            _errorMessage = ex.Message;
        }
        catch (ConcurrencyException ex)
        {
            _hadConcurrencyConflict = true;
            _errorMessage = $"{ex.Message} Click 'Reload Latest' to refresh.";
        }
        catch (Exception ex)
        {
            _errorMessage = ex.Message;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private Task RenameAsync() =>
        ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new RenameDocumentCommand(doc.Id, _editTitle, doc.Version, actor, _changeReason)),
            "Title updated.");

    private Task SaveContentAsync() =>
        ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new UpdateDocumentContentCommand(doc.Id, _editContent, doc.Version, actor, _changeReason)),
            "Content saved as a new SHA-256 chained event.");

    private async Task AddTagAsync()
    {
        var tagToAdd = _newTag;
        await ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new AddDocumentTagCommand(doc.Id, tagToAdd, doc.Version, actor, _changeReason)),
            $"Added tag #{tagToAdd.Trim().TrimStart('#').ToLowerInvariant()}.",
            syncEditorAfter: false);

        if (_errorMessage is null)
        {
            _newTag = string.Empty;
        }
    }

    private Task RemoveTagAsync(string tag) =>
        ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new RemoveDocumentTagCommand(doc.Id, tag, doc.Version, actor, _changeReason)),
            $"Removed tag #{tag}.",
            syncEditorAfter: false);

    private Task SubmitForReviewAsync() =>
        ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new SubmitForReviewCommand(doc.Id, doc.Version, _reviewCycleDays, actor, _changeReason)),
            "Submitted for four-eyes review.");

    private Task ApproveAndPublishAsync() =>
        ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new ApproveAndPublishCommand(doc.Id, doc.Version, doc.ReviewCycleDays ?? _reviewCycleDays, actor, _changeReason)),
            "Document approved and published.");

    private async Task RequestChangesAsync()
    {
        var comment = _reviewComment;
        await ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new RequestChangesCommand(doc.Id, doc.Version, comment, actor)),
            "Requested changes and unlocked document as Draft.");

        if (_errorMessage is null)
        {
            _reviewComment = string.Empty;
        }
    }

    private Task PublishAsync() =>
        ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new PublishDocumentCommand(doc.Id, doc.Version, _reviewCycleDays, actor, _changeReason)),
            "Document published.");

    private Task ArchiveAsync() =>
        ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new ArchiveDocumentCommand(doc.Id, doc.Version, actor, _changeReason)),
            "Document archived.");

    private async Task RestoreVersionAsync(int targetVersion)
    {
        await ExecuteAsync(
            (doc, actor) => Sender.SendAsync(new RestoreDocumentVersionCommand(doc.Id, targetVersion, doc.Version, actor, _changeReason)),
            $"Restored snapshot from v{targetVersion} as a new Draft event.");

        if (_errorMessage is null)
        {
            _snapshot = null;
        }
    }

    private async Task OpenCompareTabAsync()
    {
        _activeTab = EditorTab.Compare;
        if (_document is not null)
        {
            _diffFromVersion = Math.Max(0, _document.Version - 1);
            _diffToVersion = _document.Version;
            await LoadDiffAsync();
        }
    }

    private async Task LoadDiffAsync()
    {
        _errorMessage = null;
        try
        {
            _currentDiff = await DiffService.CompareVersionsAsync(Id, _diffFromVersion, _diffToVersion);
        }
        catch (Exception ex)
        {
            _errorMessage = $"Unable to compare versions: {ex.Message}";
        }
    }

    private async Task PreviewVersionAsync(int version)
    {
        _errorMessage = null;
        try
        {
            _snapshot = await TimeTravel.ReplayToVersionAsync(Id, version);
        }
        catch (Exception ex)
        {
            _errorMessage = $"Unable to replay version v{version}: {ex.Message}";
        }
    }

    private void ExitTimeTravel()
    {
        _snapshot = null;
    }

    private void ToggleJson(int version)
    {
        if (!_expandedVersions.Add(version))
        {
            _expandedVersions.Remove(version);
        }
    }

    private static string FormatStatus(DocumentStatus status) => status switch
    {
        DocumentStatus.InReview => "In Review",
        _ => status.ToString()
    };

    private static string GetStatusBadgeClass(DocumentStatus status) => status switch
    {
        DocumentStatus.InReview => "badge-inreview",
        DocumentStatus.Published => "badge-published",
        DocumentStatus.Archived => "badge-archived",
        _ => "badge-draft"
    };

    public void Dispose()
    {
        ReadStore.Changed -= OnReadStoreChanged;
        GC.SuppressFinalize(this);
    }
}
