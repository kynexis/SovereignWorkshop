using System.Text.Json.Serialization;

namespace SovereignWorkshop.Core.Models.MCP;

// Tool description as returned by MCP server
public record ToolInfo
(
    [property: JsonPropertyName("name")]
    string Name,

    [property: JsonPropertyName("description")]
    string Description,

    [property: JsonPropertyName("input_schema")]
    InputSchema? InputSchema,

    [property: JsonPropertyName("category")]
    string Category = "general",

    [property: JsonPropertyName("source_server")]
    string SourceServer = ""
);