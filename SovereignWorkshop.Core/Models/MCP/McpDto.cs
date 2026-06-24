using System.Collections.Generic;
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

// Flexible JSON Schema-ish shape used to describe tool parameters.
// Make fields nullable/optional to tolerate varying MCP servers.
public record InputSchema
(
    [property: JsonPropertyName("type")]
    string? Type,

    [property: JsonPropertyName("properties")]
    Dictionary<string, PropertyDetails>? Properties,

    [property: JsonPropertyName("required")]
    List<string>? Required
);

// Property details are intentionally flexible to match common JSON Schema shapes.
// - "type" is a string (e.g. "string") or may be omitted.
// - "enum" is a list of allowed values (optional).
// - "properties" allows nested objects.
// - "items" describes array item schema.
// - "default" and "description" are optional.
// - "nullable" flag supported as well.
public record PropertyDetails
(
    [property: JsonPropertyName("type")]
    string? Type,

    [property: JsonPropertyName("description")]
    string? Description,

    [property: JsonPropertyName("enum")]
    List<string>? Enum = null,

    [property: JsonPropertyName("properties")]
    Dictionary<string, PropertyDetails>? Properties = null,

    [property: JsonPropertyName("items")]
    PropertyDetails? Items = null,

    [property: JsonPropertyName("default")]
    object? Default = null,

    [property: JsonPropertyName("nullable")]
    bool Nullable = false
);