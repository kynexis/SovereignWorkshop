using SovereignMCPServer.Tools;
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Schema; // <-- We need the Treasury's currency type

using SovereignMCPServer.Tools.Web;
using SovereignMCPServer.Clients; // Added for ISovereignEmissaryClient

namespace SovereignMCPServer.Services;

public class McpToolManager
{
    private readonly Dictionary<string, IMcpTool> _tools;
    private readonly Dictionary<string, JSchema> _schemaCache;
    private readonly ISovereignEmissaryClient _emissaryClient; // Added to store the client

    public McpToolManager(ISovereignEmissaryClient emissaryClient) // Constructor now accepts ISovereignEmissaryClient
    {
        _emissaryClient = emissaryClient; // Store the client

        var builtInTools = GetBuiltInTools(_emissaryClient); // Pass client to GetBuiltInTools
        _tools = builtInTools.ToDictionary(tool => tool.Name, tool => tool);

        _schemaCache = new Dictionary<string, JSchema>();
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
    
    public JSchema? GetSchemaForTool(string toolName)
    {
        _schemaCache.TryGetValue(toolName, out var schema);
        return schema;
    }

    public IEnumerable<IMcpTool> GetAllTools()
    {
        return _tools.Values;
    }

    private List<IMcpTool> GetBuiltInTools(ISovereignEmissaryClient emissaryClient) // Updated signature
    {
        return new List<IMcpTool>
        {
            // new GetFileTextByPathTool(emissaryClient), // Pass client
            // new FindSymbolInProjectTool(emissaryClient), // Pass client
            new ContentBrowseTool(),
            new GoogleWebSearchTool()
        };
    }
}