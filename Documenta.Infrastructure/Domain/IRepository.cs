namespace Documenta.Infrastructure.Domain;

public interface IRepository<T> where T : AggregateRoot, new()
{
    Task SaveAsync(T aggregate, int expectedVersion, CancellationToken cancellationToken = default);
    Task<T> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
