using Newtonsoft.Json;

namespace SovereignWorkshopServer.Models.DTOs;

public record ToolInfo
(
    [JsonProperty("name")] 
    string Name,

    [JsonProperty("description")] 
    string Description,
    
    [JsonProperty("inputSchema")] 
    InputSchema InputSchema
);

public record InputSchema
(
    [JsonProperty("type")] 
    string Type,

    [JsonProperty("properties")] 
    Dictionary<string, PropertyDetails> Properties,

    [JsonProperty("required")] 
    List<string> Required
);

public record PropertyDetails
(
    [JsonProperty("type")] 
    object Type, // Can be a string or a list of strings (e.g., ["string", "null"])

    [JsonProperty("description")] 
    string Description
);
