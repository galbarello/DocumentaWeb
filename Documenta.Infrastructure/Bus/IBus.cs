namespace Documenta.Infrastructure.Bus;

public interface IBus : IPublisher, ISender
{
    void RegisterHandler<T>(Func<T, CancellationToken, Task> handler) where T : IMessage;
    void RegisterHandler<T>(Action<T> handler) where T : IMessage;
}
