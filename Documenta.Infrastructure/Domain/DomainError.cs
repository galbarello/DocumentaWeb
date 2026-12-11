namespace Documenta.Infrastructure.Domain;

/// <summary>
/// Special exception thrown by application services when a domain rule fails in an expected way.
/// Bears a stable human-readable <see cref="Name"/> key used to verify it in specifications.
/// </summary>
public class DomainError : Exception
{
    public string? Name { get; private init; }

    public DomainError(string message) : base(message)
    {
    }

    public DomainError(string message, Exception innerException) : base(message, innerException)
    {
    }

    /// <summary>
    /// Creates a domain error exception with a string name that is easily identifiable in tests.
    /// </summary>
    public static DomainError Named(string name, string format, params object[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(format);

        var message = args.Length == 0 ? format : string.Format(format, args);
        return new DomainError(message)
        {
            Name = name
        };
    }
}
