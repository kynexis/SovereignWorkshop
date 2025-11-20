using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.MCP;

namespace SovereignWorkshop.Core.Interfaces;

public interface IMcpService
{
    Task<List<ToolInfo>> GetAvailableToolsAsync(CancellationToken cancellationToken = default);
    Task<string> ExecuteToolAsync(string toolName, string payloadJson, CancellationToken cancellationToken = default);
}