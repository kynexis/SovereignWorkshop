using Newtonsoft.Json;
using System.Collections.Generic;

namespace SovereignWorkshop.Core.Models.MCP;

// Tool description as returned by MCP server
public record ToolInfo
(
    [JsonProperty("name")]
    string Name,

    [JsonProperty("description")]
    string Description,

    [JsonProperty("inputSchema")]
    InputSchema? InputSchema
);

// Flexible JSON Schema-ish shape used to describe tool parameters.
// Make fields nullable/optional to tolerate varying MCP servers.
public record InputSchema
(
    [JsonProperty("type")]
    string? Type,

    [JsonProperty("properties")]
    Dictionary<string, PropertyDetails>? Properties,

    [JsonProperty("required")]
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
    [JsonProperty("type")]
    string? Type,

    [JsonProperty("description")]
    string? Description,

    [JsonProperty("enum")]
    List<string>? Enum = null,

    [JsonProperty("properties")]
    Dictionary<string, PropertyDetails>? Properties = null,

    [JsonProperty("items")]
    PropertyDetails? Items = null,

    [JsonProperty("default")]
    object? Default = null,

    [JsonProperty("nullable")]
    bool Nullable = false
);