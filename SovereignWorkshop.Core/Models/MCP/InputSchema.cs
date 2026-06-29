using System.Text.Json.Serialization;

namespace SovereignWorkshop.Core.Models.MCP;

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