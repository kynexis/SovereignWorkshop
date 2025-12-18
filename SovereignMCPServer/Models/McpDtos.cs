using Newtonsoft.Json;
using Newtonsoft.Json.Schema;

namespace SovereignMCPServer.Models;

// --- MAIN ---
public record ToolInfo(
    [JsonProperty("name")] string Name,
    [JsonProperty("description")] string Description,
    // Some MCP frontends may expose a JSchema for input_schema; keep it nullable for flexibility.
    [JsonProperty("input_schema")] JSchema? InputSchema
);

public record ToolResponse(
    [JsonProperty("result")] object? Result = null,
    [JsonProperty("error")] string? Error = null
);

// This record defines the structure of a command arriving from the Workshop.
public record ToolExecutionRequest(
    [JsonProperty("tool_name")] string ToolName,
    [JsonProperty("payload")] string Payload
);

// --- TOOLS ---
public record FindSymbolArgs(
    [property: JsonProperty("symbol_name")] string SymbolName
);

public record SymbolLocation(
    [property: JsonProperty("file_path")] string FilePath,
    [property: JsonProperty("line_number")] int LineNumber,
    [property: JsonProperty("snippet")] string Snippet
);