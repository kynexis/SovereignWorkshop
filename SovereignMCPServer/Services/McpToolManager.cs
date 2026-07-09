using SovereignMCPServer.Clients;
using SovereignMCPServer.Tools;
using SovereignMCPServer.Tools.AST;
using SovereignMCPServer.Tools.Build;
using SovereignMCPServer.Tools.FileSystem;
using SovereignMCPServer.Tools.Git;
using SovereignMCPServer.Tools.Kanban;

namespace SovereignMCPServer.Services;

public class McpToolManager
{
    private readonly Dictionary<string, IMcpTool> _tools;
    private readonly Dictionary<string, object> _schemaCache;
    private readonly ISovereignEmissaryClient _emissaryClient;
    private readonly SovereignServerClient? _serverClient;
    public string WorkspaceRoot { get; }
    public string ServerName { get; }

    public McpToolManager(
        ISovereignEmissaryClient emissaryClient,
        string workspaceRoot,
        string serverName = "SovereignLocal",
        string? serverUrl = null,
        string defaultProjectName = "Sovereign Workshop")
    {
        _emissaryClient = emissaryClient;
        WorkspaceRoot = Path.GetFullPath(workspaceRoot);
        ServerName = serverName;
        _serverClient = !string.IsNullOrWhiteSpace(serverUrl)
            ? new SovereignServerClient(serverUrl, Microsoft.Extensions.Logging.LoggerFactory.Create(_ => { }).CreateLogger(typeof(SovereignServerClient).FullName!))
            : null;

        var builtInTools = GetBuiltInTools(_emissaryClient, _serverClient, WorkspaceRoot, defaultProjectName);
        _tools = builtInTools.ToDictionary(tool => tool.Name, tool => tool);

        _schemaCache = new Dictionary<string, object>();
        foreach (var tool in _tools.Values)
        {
            var schema = JsonSchemaHelper.GenerateSchema(tool.ArgType);
            _schemaCache[tool.Name] = schema;
        }
    }

    public IMcpTool? GetTool(string toolName)
    {
        _tools.TryGetValue(toolName, out var tool);
        return tool;
    }

    public object? GetSchemaForTool(string toolName)
    {
        _schemaCache.TryGetValue(toolName, out var schema);
        return schema;
    }

    public IEnumerable<IMcpTool> GetAllTools()
    {
        return _tools.Values;
    }

    public static bool IsWithinWorkspace(string fullPath, string workspaceRoot)
    {
        return fullPath.StartsWith(workspaceRoot, StringComparison.Ordinal)
            || fullPath.Equals(workspaceRoot, StringComparison.Ordinal);
    }

    public static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".git", ".idea", ".vs", ".vscode", "packages", "dist", ".vite"
    };

    public static bool IsIgnoredPath(string relativePath)
    {
        var segments = relativePath.Split('/', '\\');
        return segments.Any(s => IgnoredDirectories.Contains(s));
    }

    private List<IMcpTool> GetBuiltInTools(
        ISovereignEmissaryClient emissaryClient,
        SovereignServerClient? serverClient,
        string workspaceRoot,
        string defaultProjectName)
    {
        var tools = new List<IMcpTool>
        {
            new ReadFile(workspaceRoot),
            new EditFile(workspaceRoot),
            new ListDirectory(workspaceRoot),
            new GrepFile(workspaceRoot),
            new GlobFile(workspaceRoot),
            new WriteFile(workspaceRoot),
            new GetClassStructure(workspaceRoot),
            new GetMethodDefinition(workspaceRoot),
            new FindImplementations(workspaceRoot),
            new RunBuild(workspaceRoot),
            new Tools.Git.GitDiff(workspaceRoot)
        };

        if (serverClient != null)
        {
            tools.Add(new ListTasks(serverClient, defaultProjectName));
            tools.Add(new GetTask(serverClient));
            tools.Add(new CreateTask(serverClient, defaultProjectName));
            tools.Add(new UpdateTask(serverClient));
        }

        return tools;
    }
}
