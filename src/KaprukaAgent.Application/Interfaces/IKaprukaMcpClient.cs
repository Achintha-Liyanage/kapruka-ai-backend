namespace KaprukaAgent.Application.Interfaces;

public interface IKaprukaMcpClient
{
    Task<string> CallToolAsync(string toolName, Dictionary<string, object?> arguments, CancellationToken cancellationToken = default);
}
