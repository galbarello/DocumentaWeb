using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Domain;

namespace Documenta.Domain.Documents;

public sealed class DocumentCommandHandlers(IRepository<DocumentAggregate> repository)
{
    private readonly IRepository<DocumentAggregate> _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public void RegisterOn(IBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        bus.RegisterHandler<CreateDocumentCommand>(HandleAsync);
        bus.RegisterHandler<RenameDocumentCommand>(HandleAsync);
        bus.RegisterHandler<UpdateDocumentContentCommand>(HandleAsync);
        bus.RegisterHandler<AddDocumentTagCommand>(HandleAsync);
        bus.RegisterHandler<RemoveDocumentTagCommand>(HandleAsync);
        bus.RegisterHandler<PublishDocumentCommand>(HandleAsync);
        bus.RegisterHandler<ArchiveDocumentCommand>(HandleAsync);
    }

    public async Task HandleAsync(CreateDocumentCommand command, CancellationToken cancellationToken = default)
    {
        var aggregate = DocumentAggregate.Create(command.DocumentId, command.Title, command.Content);
        await _repository.SaveAsync(aggregate, expectedVersion: -1, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(RenameDocumentCommand command, CancellationToken cancellationToken = default)
    {
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.Rename(command.Title);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(UpdateDocumentContentCommand command, CancellationToken cancellationToken = default)
    {
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.UpdateContent(command.Content);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(AddDocumentTagCommand command, CancellationToken cancellationToken = default)
    {
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.AddTag(command.Tag);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(RemoveDocumentTagCommand command, CancellationToken cancellationToken = default)
    {
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.RemoveTag(command.Tag);
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(PublishDocumentCommand command, CancellationToken cancellationToken = default)
    {
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.Publish();
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(ArchiveDocumentCommand command, CancellationToken cancellationToken = default)
    {
        var aggregate = await _repository.GetByIdAsync(command.DocumentId, cancellationToken).ConfigureAwait(false);
        aggregate.Archive();
        await _repository.SaveAsync(aggregate, command.ExpectedVersion, cancellationToken).ConfigureAwait(false);
    }
}
