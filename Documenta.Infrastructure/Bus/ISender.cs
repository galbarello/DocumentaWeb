namespace Documenta.Infrastructure.Bus;

public interface ISender
{
    Task SendAsync<T>(T command, CancellationToken cancellationToken = default) where T : Command;
}
