using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.MCP;
using System.Collections.Concurrent;
using System.Text;

namespace SovereignWorkshop.Server.Services;

public interface IToolRegistryService
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    IEnumerable<ToolInfo> GetToolDefinitions();
    string GetToolsForSystemPrompt();
    string GetToolDefinitionsForLlamaServer(string[]? toolNames = null);
}

/// <summary>
/// Manages the registration and retrieval of tools available to the AI agent.
/// It fetches tool definitions from the SovereignMCPServer.
/// </summary>
public class ToolRegistryService : IToolRegistryService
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
        var builtIn = new[]
        {
            new ToolInfo(
                "ask_question",
                "Ask the user a clarifying question. Use when the plan has ambiguities or requires a decision. The user's answer will be returned as the tool result.",
                new InputSchema("object", new Dictionary<string, PropertyDetails>
                {
                    ["question"] = new PropertyDetails("string", "The question to ask the user"),
                    ["context"] = new PropertyDetails("string", "Brief context explaining why this question is being asked")
                }, new List<string> { "question" })
            ),
            new ToolInfo(
                "explore_codebase",
                "Delegate a codebase exploration task to a transient explorer agent. Use for complex investigations requiring extensive search across many files or understanding complex flows. For quick lookups (1-3 files), use glob/grep/read_file directly instead. The explorer returns synthesized natural-language findings.",
                new InputSchema("object", new Dictionary<string, PropertyDetails>
                {
                    ["query"] = new PropertyDetails("string", "Descriptive query for what to explore in the codebase. Be specific about what information is needed."),
                    ["scope"] = new PropertyDetails("string", "Optional scope hint: e.g. 'all projects', 'SovereignMCPServer', 'SovereignWorkshop.Server'")
                }, new List<string> { "query" })
            )
        };

        return builtIn.Concat(_toolsCache.Values);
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
    
    /// <summary>
    /// Produces modern OpenAI/llama-server-compatible tool definitions JSON (array of tool objects).
    /// Consumers can include this JSON as the 'tools' parameter when calling llama-server.
    /// Uses System.Text.Json for serialization so embedded JsonElement values are preserved.
    /// </summary>
    public string GetToolDefinitionsForLlamaServer(string[]? toolNames = null)
    {
        var tools = GetToolDefinitions().ToList();

        if (toolNames != null && toolNames.Length > 0)
        {
            var nameSet = new HashSet<string>(toolNames, StringComparer.OrdinalIgnoreCase);
            tools = tools.Where(t => nameSet.Contains(t.Name)).ToList();
        }

        if (!tools.Any()) return "[]";

        var toolList = new List<object>();
        foreach (var tool in tools)
        {
            // Convert InputSchema -> JsonElement (OpenAI-style JSON Schema). Use a safe fallback.
            System.Text.Json.JsonElement parameters;
            var maybe = tool.InputSchema?.ToOpenAiJsonSchema();
            if (maybe.HasValue)
            {
                parameters = maybe.Value;
            }
            else
            {
                // fallback empty object with expected shape
                using var doc = System.Text.Json.JsonDocument.Parse("{\"type\":\"object\",\"properties\":{},\"required\":[]}");
                parameters = doc.RootElement.Clone();
            }

            // Wrap each function definition in the modern tool structure
            toolList.Add(new
            {
                type = "function",
                function = new
                {
                    name = tool.Name,
                    description = tool.Description,
                    parameters // this is a JsonElement and will be serialized correctly by System.Text.Json
                }
            });
        }

        // Use System.Text.Json to serialize so JsonElement is handled correctly.
        return System.Text.Json.JsonSerializer.Serialize(toolList);
    }
}
