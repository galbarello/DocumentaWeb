using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Documenta.Infrastructure.Domain;

public abstract class AggregateRoot
{
    private static readonly ConcurrentDictionary<(Type AggregateType, Type EventType), MethodInfo?> ApplyMethodCache = new();
    private readonly List<Event> _changes = [];

    public abstract Guid Id { get; }
    public int Version { get; protected set; } = -1;

    public IReadOnlyCollection<Event> GetUncommittedChanges() => _changes.AsReadOnly();

    public void MarkChangesAsCommitted()
    {
        Version += _changes.Count;
        _changes.Clear();
    }

    public void LoadsFromHistory(IEnumerable<Event> history)
    {
        ArgumentNullException.ThrowIfNull(history);

        foreach (var @event in history)
        {
            ApplyChange(@event, isNew: false);
            Version++;
        }
    }

    protected void ApplyChange(Event @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ApplyChange(@event, isNew: true);
    }

    private void ApplyChange(Event @event, bool isNew)
    {
        var method = ApplyMethodCache.GetOrAdd(
            (GetType(), @event.GetType()),
            static key => key.AggregateType.GetMethod(
                "Apply",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                [key.EventType],
                modifiers: null));

        if (method is null)
        {
            throw new InvalidOperationException(
                $"Aggregate '{GetType().Name}' does not define an Apply({@event.GetType().Name}) method.");
        }

        try
        {
            method.Invoke(this, [@event]);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        }

        if (isNew)
        {
            _changes.Add(@event);
        }
    }
}
