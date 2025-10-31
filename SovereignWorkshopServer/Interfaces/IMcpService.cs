using SovereignWorkshopServer.Models.DTOs;

namespace SovereignWorkshopServer.Interfaces;

public interface IMcpService
{
    Task<List<ToolInfo>> GetAvailableToolsAsync(CancellationToken cancellationToken = default);
    Task<string> ExecuteToolAsync(string toolName, string payloadJson, CancellationToken cancellationToken = default);
}