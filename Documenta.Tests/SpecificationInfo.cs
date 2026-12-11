using Documenta.Infrastructure;

namespace Documenta.Tests;

public class SpecificationInfo
{
    public string GroupName { get; init; } = string.Empty;
    public string CaseName { get; init; } = string.Empty;
    public Event[] Given { get; init; } = [];
    public Command? When { get; init; }
    public Event[] Then { get; init; } = [];
}
