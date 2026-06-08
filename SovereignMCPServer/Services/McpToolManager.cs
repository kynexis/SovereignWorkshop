using SovereignMCPServer.Tools;
using System;
using System.Collections.Generic;
using System.Linq;
using SovereignMCPServer.Clients; // Added for ISovereignEmissaryClient

namespace SovereignMCPServer.Services;

public class McpToolManager
{
    private readonly Dictionary<string, IMcpTool> _tools;
    private readonly Dictionary<string, object> _schemaCache;
    private readonly ISovereignEmissaryClient _emissaryClient; // Added to store the client

    public McpToolManager(ISovereignEmissaryClient emissaryClient) // Constructor now accepts ISovereignEmissaryClient
    {
        _emissaryClient = emissaryClient; // Store the client

        var builtInTools = GetBuiltInTools(_emissaryClient); // Pass client to GetBuiltInTools
        _tools = builtInTools.ToDictionary(tool => tool.Name, tool => tool);

        _schemaCache = new Dictionary<string, object>();
        foreach (var tool in _tools.Values)
        {
            var schema = JsonSchemaHelper.GenerateSchema(tool.ArgType);
            _schemaCache[tool.Name] = schema;
        }
        Console.WriteLine("--- TREASURY AUDIT ---");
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

    private List<IMcpTool> GetBuiltInTools(ISovereignEmissaryClient emissaryClient) 
    {
        return new List<IMcpTool>
        {
            new SovereignMCPServer.Tools.FileSystem.ReadFile(),
            new SovereignMCPServer.Tools.FileSystem.EditFile(),
            new SovereignMCPServer.Tools.FileSystem.ListDirectory(),
            new SovereignMCPServer.Tools.FileSystem.GrepFile(),
            new SovereignMCPServer.Tools.FileSystem.GlobFile(),
            new SovereignMCPServer.Tools.FileSystem.WriteFile()
        };
    }
}
