using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Services;

public interface IMcpService
{
    Task<List<ToolInfo>> GetAvailableToolsAsync(CancellationToken cancellationToken = default);
    Task<string> ExecuteToolAsync(string toolName, string payloadJson, CancellationToken cancellationToken = default);
}