using Documenta.Domain.ReadModels;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.Documents;

public sealed class DocumentCommandHandlers(
    IRepository<DocumentAggregate> repository,
    DocumentTimeTravelService? timeTravel = null)
{
    private readonly IRepository<DocumentAggregate> _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    private readonly DocumentTimeTravelService? _timeTravel = timeTravel;

    public void RegisterOn(IBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        bus.RegisterHandler<CreateDocumentCommand>(HandleAsync);
        bus.RegisterHandler<RenameDocumentCommand>(HandleAsync);
        bus.RegisterHandler<UpdateDocumentContentCommand>(HandleAsync);
        bus.RegisterHandler<AddDocumentTagCommand>(HandleAsync);
        bus.RegisterHandler<RemoveDocumentTagCommand>(HandleAsync);
        bus.RegisterHandler<SubmitForReviewCommand>(HandleAsync);
        bus.RegisterHandler<ApproveAndPublishCommand>(HandleAsync);
        bus.RegisterHandler<RequestChangesCommand>(HandleAsync);
        bus.RegisterHandler<PublishDocumentCommand>(HandleAsync);
        bus.RegisterHandler<ArchiveDocumentCommand>(HandleAsync);
        bus.RegisterHandler<RestoreDocumentVersionCommand>(HandleAsync);
    }

    public async Task HandleAsync(CreateDocumentCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanEdit(command.Actor);
        var aggregate = DocumentAggregate.Create(
            command.DocumentId,
            command.Title,
            command.Content,
            actor: command.Actor,
            changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, expectedVersion: -1, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(RenameDocumentCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanEdit(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.Rename(command.Title, actor: command.Actor, changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(UpdateDocumentContentCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanEdit(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.UpdateContent(command.Content, actor: command.Actor, changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(AddDocumentTagCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanEdit(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.AddTag(command.Tag, actor: command.Actor, changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(RemoveDocumentTagCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanEdit(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.RemoveTag(command.Tag, actor: command.Actor, changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(SubmitForReviewCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanEdit(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.SubmitForReview(
            command.ReviewCycleDays,
            actor: command.Actor,
            changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(ApproveAndPublishCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanApproveOrArchive(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.ApproveAndPublish(
            command.ReviewCycleDays,
            actor: command.Actor,
            changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(RequestChangesCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanApproveOrArchive(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.RequestChanges(command.Comment, actor: command.Actor);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(PublishDocumentCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanApproveOrArchive(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.Publish(
            reviewCycleDays: command.ReviewCycleDays,
            actor: command.Actor,
            changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(ArchiveDocumentCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanApproveOrArchive(command.Actor);
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.Archive(actor: command.Actor, changeReason: command.ChangeReason);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(RestoreDocumentVersionCommand command, CancellationToken cancellationToken = default)
    {
        DocumentAuthorization.EnsureCanEdit(command.Actor);

        if (_timeTravel is null)
        {
            throw new InvalidOperationException("DocumentTimeTravelService must be provided to restore versions.");
        }

        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        if (command.TargetVersion < 0 || command.TargetVersion > aggregate.Version)
        {
            throw DomainError.Named(
                "invalid-restore-version",
                "Cannot restore version v{0}; current version is v{1}.",
                command.TargetVersion,
                aggregate.Version);
        }

        var snapshot = await _timeTravel
            .ReplayToVersionAsync(command.DocumentId, command.TargetVersion, cancellationToken)
            .ConfigureAwait(false);

        aggregate.RestoreFromSnapshot(
            command.TargetVersion,
            snapshot.Title,
            snapshot.Content,
            snapshot.Tags,
            actor: command.Actor,
            changeReason: command.ChangeReason);

        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }
}
