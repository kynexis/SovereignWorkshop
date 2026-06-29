using System.Text.Json.Serialization;

namespace SovereignWorkshop.Core.Models.MCP;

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