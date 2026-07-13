using System.Collections.Concurrent;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.MCP;

namespace SovereignWorkshop.Server.Services.MCP;

public interface IToolRegistryService
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    IEnumerable<ToolInfo> GetToolDefinitions();
    IEnumerable<ToolInfo> GetToolDefinitionsForCategories(IEnumerable<string> categories);
    string GetToolDefinitionsForHermesPrompt(IEnumerable<string> categories);
    HashSet<string> GetCategories();
    IEnumerable<ToolInfo> GetToolsForServer(string serverName);
}

public class ToolRegistryService : IToolRegistryService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ToolRegistryService> _logger;
    private readonly ConcurrentDictionary<string, ToolInfo> _toolsByName = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, List<string>>
        _toolsByCategory = new(StringComparer.OrdinalIgnoreCase);

    public ToolRegistryService(IServiceScopeFactory scopeFactory, ILogger<ToolRegistryService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Initializing ToolRegistryService...");

        // Clear previous state safely
        _toolsByName.Clear();
        _toolsByCategory.Clear();

        // 1. Safe registration of built-in tools (always available)
        try
        {
            foreach (var builtIn in GetBuiltInTools())
            {
                _toolsByName[builtIn.Name] = builtIn;
                _toolsByCategory.AddOrUpdate(
                    builtIn.Category,
                    _ => new List<string> { builtIn.Name },
                    (_, list) =>
                    {
                        list.Add(builtIn.Name);
                        return list;
                    });
                _logger.LogInformation("Registered built-in tool: {ToolName}", builtIn.Name);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to register built-in tools.");
        }

        // 2. Isolated safe registration of external MCP tools
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var mcpService = scope.ServiceProvider.GetRequiredService<IMcpService>();

            var mcpTools = await mcpService.GetAvailableToolsAsync(cancellationToken);
            foreach (var mcpTool in mcpTools)
            {
                _toolsByName[mcpTool.Name] = mcpTool;
                _toolsByCategory.AddOrUpdate(
                    mcpTool.Category,
                    _ => new List<string> { mcpTool.Name },
                    (_, list) =>
                    {
                        list.Add(mcpTool.Name);
                        return list;
                    });
                _logger.LogInformation("Registered MCP tool: {ToolName} (category: {Category}, server: {Server})",
                    mcpTool.Name, mcpTool.Category, mcpTool.SourceServer);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to fetch tools from MCP Server. External tools will be unavailable, but built-in tools remain active.");
        }

        _logger.LogInformation(
            "ToolRegistryService initialized. {Count} tools registered across {CategoryCount} categories.",
            _toolsByName.Count, _toolsByCategory.Count);
    }

    public IEnumerable<ToolInfo> GetToolDefinitions()
    {
        return _toolsByName.Values;
    }

    public IEnumerable<ToolInfo> GetToolDefinitionsForCategories(IEnumerable<string> categories)
    {
        _logger.LogDebug(
            "Registry lookup requested for categories: {Categories}. Registered categories in cache: {KnownCategories}",
            string.Join(", ", categories), string.Join(", ", _toolsByCategory.Keys));

        var categorySet = new HashSet<string>(categories, StringComparer.OrdinalIgnoreCase);
        var toolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var category in categorySet)
        {
            if (_toolsByCategory.TryGetValue(category, out var names))
            {
                foreach (var name in names)
                    toolNames.Add(name);
            }
        }

        var results = new List<ToolInfo>();
        foreach (var name in toolNames)
        {
            if (_toolsByName.TryGetValue(name, out var tool))
                results.Add(tool);
        }

        return results;
    }

    public HashSet<string> GetCategories()
    {
        return _toolsByCategory.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public IEnumerable<ToolInfo> GetToolsForServer(string serverName)
    {
        return _toolsByName.Values.Where(t =>
            string.Equals(t.SourceServer, serverName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Produces a human-readable Hermes-format tool definitions block for the system prompt.
    /// Uses <tool_call>...</tool_call> markers for tool invocation.
    /// </summary>
    public string GetToolDefinitionsForHermesPrompt(IEnumerable<string> categories)
        {
            var tools = GetToolDefinitionsForCategories(categories).ToList();
            if (!tools.Any()) return string.Empty;

            var sb = new StringBuilder();
            sb.AppendLine("You have access to the following tools:");
            sb.AppendLine();

            foreach (var tool in tools)
            {
                sb.AppendLine($"Tool: {tool.Name}");
                sb.AppendLine($"Description: {tool.Description}");
                sb.AppendLine($"Parameters: {System.Text.Json.JsonSerializer.Serialize(tool.InputSchema ?? new InputSchema("object", new Dictionary<string, PropertyDetails>(), new List<string>()))}");
                sb.AppendLine();
            }

            sb.AppendLine("To use a tool, output a JSON object wrapped in special markers:");
            sb.AppendLine("<tool_call>{\"name\":\"tool_name\",\"arguments\":{\"param1\":\"value1\"}}");
            sb.AppendLine("</tool_call>");
            sb.AppendLine();
            sb.AppendLine("You can call multiple tools in a single response. Put each call in its own <tool_call>...</tool_call> block.");

            return sb.ToString();
        }

    static ToolInfo[] GetBuiltInTools()
    {
        return new[]
        {
            new ToolInfo(
                "ask_question",
                "Ask the user a clarifying question. Use when the plan has ambiguities or requires a decision. The user's answer will be returned as the tool result.",
                new InputSchema("object", new Dictionary<string, PropertyDetails>
                {
                    ["question"] = new PropertyDetails("string", "The question to ask the user"),
                    ["context"] = new PropertyDetails("string",
                        "Brief context explaining why this question is being asked")
                }, new List<string> { "question" }),
                ToolCategories.BuiltinTerminal,
                "BuiltIn"
            ),
            new ToolInfo(
                "explore_codebase",
                "Delegate a codebase exploration task to a transient explorer agent. Use for complex investigations requiring extensive search across many files or understanding complex flows. For quick lookups (1-3 files), use glob/grep/read_file directly instead. The explorer returns synthesized natural-language findings.",
                new InputSchema("object", new Dictionary<string, PropertyDetails>
                {
                    ["query"] = new PropertyDetails("string",
                        "Descriptive query for what to explore in the codebase. Be specific about what information is needed."),
                    ["scope"] = new PropertyDetails("string",
                        "Optional scope hint: e.g. 'all projects', 'SovereignMCPServer', 'SovereignWorkshop.Server'")
                }, new List<string> { "query" }),
                ToolCategories.BuiltinChat,
                "BuiltIn"
            ),
            new ToolInfo(
                "update_todo",
                "Write the final grounded plan as GFM markdown to TODO.md. Use this tool when the plan is finalized and grounded. The markdown must use GFM task-list format with ## Milestone headers and - [ ] step checkboxes.",
                new InputSchema("object", new Dictionary<string, PropertyDetails>
                {
                    ["content"] = new PropertyDetails("string",
                        "The complete GFM markdown content for the plan, including milestones and steps.")
                }, new List<string> { "content" }),
                ToolCategories.BuiltinChat,
                "BuiltIn"
            )
        };
    }
}