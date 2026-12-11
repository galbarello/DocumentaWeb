using Documenta.Infrastructure;

namespace Documenta.Tests;

/// <summary>
/// Helper event that allows test domain services to be configured as lightweight event-sourced steps.
/// </summary>
public sealed class SpecSetupEvent : Event, IAmFakeEventForTesting
{
    private readonly string _describe;

    public string? FakeType => null;
    public Action Apply { get; }

    public SpecSetupEvent(Action apply, string describe, params object[] args)
    {
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(describe);

        Apply = apply;
        _describe = args.Length == 0 ? describe : string.Format(describe, args);
    }

    public override string ToString() => _describe;
}
