using SovereignMCPServer.Tools;
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Schema; // <-- We need the Treasury's currency type

namespace SovereignMCPServer.Services;

public class McpToolManager
{
    // The master registry of all tools, keyed by their unique name for fast lookups.
    private readonly Dictionary<string, IMcpTool> _tools;

    // --- THE UPGRADE: The Schema Treasury ---
    // This cache will hold our pre-generated schemas, saving us from the Tollbooth.
    private readonly Dictionary<string, JSchema> _schemaCache;

    // The constructor is where the magic happens. It's the "forge" that builds our tool list at startup.
    public McpToolManager()
    {
        // --- STAGE 1: Forging the Tools ---
        // Following the Kotlin blueprint, we get our list of built-in tools...
        var builtInTools = GetBuiltInTools();
        // ...and load them into our fast-lookup dictionary.
        _tools = builtInTools.ToDictionary(tool => tool.Name, tool => tool);

        // --- STAGE 2: Cataloging the Schemas ---
        // Now, we fill our Treasury. This runs only ONCE on server startup.
        _schemaCache = new Dictionary<string, JSchema>();
        foreach (var tool in _tools.Values)
        {
            // We generate the schema for each tool...
            var schema = JsonSchemaHelper.GenerateSchema(tool.ArgType);
            // ...and store it in our cache, ready for instant retrieval.
            _schemaCache[tool.Name] = schema;
        }
        Console.WriteLine("--- TREASURY AUDIT ---");
        foreach (var entry in _schemaCache)
        {
            Console.WriteLine($"Cached schema for key: '{entry.Key}'");
        }
        Console.WriteLine("--- END AUDIT ---");
    }

    // --- Public methods for the rest of the app to use ---

    public IMcpTool? GetTool(string toolName)
    {
        _tools.TryGetValue(toolName, out var tool);
        return tool;
    }
    
    // --- NEW: A method to access our Treasury ---
    public JSchema? GetSchemaForTool(string toolName)
    {
        _schemaCache.TryGetValue(toolName, out var schema);
        return schema;
    }

    public IEnumerable<IMcpTool> GetAllTools()
    {
        return _tools.Values;
    }

    // --- The Armory: This is where we explicitly list our core tools ---
    private List<IMcpTool> GetBuiltInTools()
    {
        return new List<IMcpTool>
        {
            new GetFileTextByPathTool(),
            new FindSymbolInProjectTool(),
        };
    }
}