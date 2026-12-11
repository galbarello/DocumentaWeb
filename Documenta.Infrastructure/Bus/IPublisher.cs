namespace Documenta.Infrastructure.Bus;

public interface IPublisher
{
    Task PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : Event;
}
