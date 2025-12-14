using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.MCP;
using System.Collections.Concurrent;
using System.Text;

namespace SovereignWorkshop.Server.Services;

/// <summary>
/// Manages the registration and retrieval of tools available to the AI agent.
/// It fetches tool definitions from the SovereignMCPServer.
/// </summary>
public class ToolRegistryService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ToolRegistryService> _logger;
    private readonly ConcurrentDictionary<string, ToolInfo> _toolsCache = new();

    public ToolRegistryService(IServiceScopeFactory scopeFactory, ILogger<ToolRegistryService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <summary>
    /// Initializes the tool registry by fetching tools from the MCP server.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Initializing ToolRegistryService by fetching tools from MCP Server...");
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var mcpService = scope.ServiceProvider.GetRequiredService<IMcpService>();

            var mcpTools = await mcpService.GetAvailableToolsAsync(cancellationToken);
            _toolsCache.Clear();
            foreach (var mcpTool in mcpTools)
            {
                _toolsCache[mcpTool.Name] = mcpTool;
                _logger.LogInformation("Registered tool: {ToolName}", mcpTool.Name);
            }
            _logger.LogInformation("ToolRegistryService initialized. {Count} tools registered.", _toolsCache.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize ToolRegistryService. Agent functionality may be limited.");
        }
    }

    public IEnumerable<ToolInfo> GetToolDefinitions()
    {
        return _toolsCache.Values;
    }
    
    /// <summary>
    /// Formats the cached tool definitions into the Qwen3 XML block for the system prompt.
    /// </summary>
    public string GetToolsForSystemPrompt()
    {
        var tools = GetToolDefinitions();
        if (!tools.Any())
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine("<tool_code>");
        sb.AppendLine("[");
        var toolList = new List<string>();
        foreach (var tool in tools)
        {
            var parametersJson = tool.InputSchema?.ToString() ?? "{}";
            toolList.Add($@"{{""name"": ""{tool.Name}"", ""description"": ""{tool.Description}"", ""parameters"": {parametersJson}}}");
        }
        sb.AppendLine(string.Join(",\n", toolList));
        sb.AppendLine("]");
        sb.AppendLine("</tool_code>");
        return sb.ToString();
    }
}
