namespace Documenta.Infrastructure;

public abstract class Event : IMessage
{
    public int Version { get; set; }
}
