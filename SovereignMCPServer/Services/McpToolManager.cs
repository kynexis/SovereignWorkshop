using SovereignMCPServer.Tools;
using System;
using System.Collections.Generic;
using System.Linq;
using SovereignMCPServer.Clients;

namespace SovereignMCPServer.Services;

public class McpToolManager
{
    private readonly Dictionary<string, IMcpTool> _tools;
    private readonly Dictionary<string, object> _schemaCache;
    private readonly ISovereignEmissaryClient _emissaryClient;
    public string WorkspaceRoot { get; }

    public McpToolManager(ISovereignEmissaryClient emissaryClient, string workspaceRoot)
    {
        _emissaryClient = emissaryClient;
        WorkspaceRoot = Path.GetFullPath(workspaceRoot);

        var builtInTools = GetBuiltInTools(_emissaryClient, WorkspaceRoot);
        _tools = builtInTools.ToDictionary(tool => tool.Name, tool => tool);

        _schemaCache = new Dictionary<string, object>();
        foreach (var tool in _tools.Values)
        {
            var schema = JsonSchemaHelper.GenerateSchema(tool.ArgType);
            _schemaCache[tool.Name] = schema;
        }
        Console.WriteLine($"--- TREASURY AUDIT (workspace: {WorkspaceRoot}) ---");
        foreach (var entry in _schemaCache)
        {
            Console.WriteLine($"Cached schema for key: '{entry.Key}'");
        }
        Console.WriteLine("--- END AUDIT ---");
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

    private List<IMcpTool> GetBuiltInTools(ISovereignEmissaryClient emissaryClient, string workspaceRoot)
    {
        return new List<IMcpTool>
        {
            new SovereignMCPServer.Tools.FileSystem.ReadFile(workspaceRoot),
            new SovereignMCPServer.Tools.FileSystem.EditFile(workspaceRoot),
            new SovereignMCPServer.Tools.FileSystem.ListDirectory(workspaceRoot),
            new SovereignMCPServer.Tools.FileSystem.GrepFile(workspaceRoot),
            new SovereignMCPServer.Tools.FileSystem.GlobFile(workspaceRoot),
            new SovereignMCPServer.Tools.FileSystem.WriteFile(workspaceRoot),
            new SovereignMCPServer.Tools.AST.GetClassStructure(workspaceRoot),
            new SovereignMCPServer.Tools.AST.GetMethodDefinition(workspaceRoot),
            new SovereignMCPServer.Tools.AST.FindImplementations(workspaceRoot),
            new SovereignMCPServer.Tools.Build.RunBuild(workspaceRoot)
        };
    }
}
