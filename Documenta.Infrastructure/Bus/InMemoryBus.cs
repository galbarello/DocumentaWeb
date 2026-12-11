using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Documenta.Infrastructure.Bus;

public class InMemoryBus : IBus
{
    private readonly ConcurrentDictionary<Type, ImmutableArray<Func<IMessage, CancellationToken, Task>>> _routes = new();

    public void RegisterHandler<T>(Func<T, CancellationToken, Task> handler) where T : IMessage
    {
        ArgumentNullException.ThrowIfNull(handler);

        Func<IMessage, CancellationToken, Task> wrapped = (message, ct) => handler((T)message, ct);
        _routes.AddOrUpdate(
            typeof(T),
            _ => [wrapped],
            (_, existing) => existing.Add(wrapped));
    }

    public void RegisterHandler<T>(Action<T> handler) where T : IMessage
    {
        ArgumentNullException.ThrowIfNull(handler);

        RegisterHandler<T>((message, _) =>
        {
            handler(message);
            return Task.CompletedTask;
        });
    }

    public async Task SendAsync<T>(T command, CancellationToken cancellationToken = default) where T : Command
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!_routes.TryGetValue(command.GetType(), out var handlers) || handlers.IsEmpty)
        {
            throw new InvalidOperationException($"No handler registered for command '{command.GetType().Name}'.");
        }

        if (handlers.Length != 1)
        {
            throw new InvalidOperationException($"Cannot send command '{command.GetType().Name}' to more than one handler.");
        }

        await handlers[0](command, cancellationToken).ConfigureAwait(false);
    }

    public async Task PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : Event
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (!_routes.TryGetValue(@event.GetType(), out var handlers) || handlers.IsEmpty)
        {
            return;
        }

        foreach (var handler in handlers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await handler(@event, cancellationToken).ConfigureAwait(false);
        }
    }
}
