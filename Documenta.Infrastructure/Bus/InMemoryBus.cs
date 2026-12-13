using System.Collections.Concurrent;
using System.Collections.Immutable;
using Documenta.Infrastructure.Observability;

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

        var commandName = command.GetType().Name;
        using var activity = DocumentaTelemetry.ActivitySource.StartActivity("cqrs.command");
        activity?.SetTag("command.type", commandName);

        if (!_routes.TryGetValue(command.GetType(), out var handlers) || handlers.IsEmpty)
        {
            var ex = new InvalidOperationException($"No handler registered for command '{commandName}'.");
            DocumentaTelemetry.RecordException(activity, ex);
            throw ex;
        }

        if (handlers.Length != 1)
        {
            var ex = new InvalidOperationException($"Cannot send command '{commandName}' to more than one handler.");
            DocumentaTelemetry.RecordException(activity, ex);
            throw ex;
        }

        try
        {
            await handlers[0](command, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DocumentaTelemetry.RecordException(activity, ex);
            throw;
        }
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
