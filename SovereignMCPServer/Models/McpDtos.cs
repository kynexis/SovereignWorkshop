using System.Text.Json.Serialization;

namespace SovereignMCPServer.Models;

// --- MAIN ---
public record ToolInfo(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    // Some MCP frontends may expose a JSON Schema for input_schema; keep it nullable for flexibility.
    [property: JsonPropertyName("input_schema")] object? InputSchema
);

public record ToolResponse(
    [property: JsonPropertyName("result")] object? Result = null,
    [property: JsonPropertyName("error")] string? Error = null
);

// This record defines the structure of a command arriving from the Workshop.
public record ToolExecutionRequest(
    [property: JsonPropertyName("tool_name")] string ToolName,
    [property: JsonPropertyName("payload")] string Payload
);

// --- TOOLS ---
public record FindSymbolArgs(
    [property: JsonPropertyName("symbol_name")] string SymbolName
);

public record SymbolLocation(
    [property: JsonPropertyName("file_path")] string FilePath,
    [property: JsonPropertyName("line_number")] int LineNumber,
    [property: JsonPropertyName("snippet")] string Snippet
);
