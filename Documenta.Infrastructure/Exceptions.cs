namespace Documenta.Infrastructure;

public class AggregateNotFoundException : Exception
{
    public Guid? AggregateId { get; }

    public AggregateNotFoundException()
    {
    }

    public AggregateNotFoundException(Guid aggregateId)
        : base($"Aggregate '{aggregateId}' was not found.")
    {
        AggregateId = aggregateId;
    }

    public AggregateNotFoundException(string message)
        : base(message)
    {
    }

    public AggregateNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public class ConcurrencyException : Exception
{
    public Guid? AggregateId { get; }
    public int? ExpectedVersion { get; }
    public int? ActualVersion { get; }

    public ConcurrencyException()
    {
    }

    public ConcurrencyException(Guid aggregateId, int expectedVersion, int actualVersion)
        : base($"Concurrency conflict for aggregate '{aggregateId}': expected version {expectedVersion}, actual version {actualVersion}.")
    {
        AggregateId = aggregateId;
        ExpectedVersion = expectedVersion;
        ActualVersion = actualVersion;
    }

    public ConcurrencyException(string message)
        : base(message)
    {
    }

    public ConcurrencyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
