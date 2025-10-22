// These records are the "diplomatic papers" for our Workshop.
// They define the exact structure of the information coming from the McpServer.
using Newtonsoft.Json; // Added using statement

// Their accuracy is paramount, paid for by the trials of the Great Serialization War.

namespace SovereignWorkshopServer.Models;

public record ToolInfo
(
    [JsonProperty("name")] 
    string Name,

    [JsonProperty("description")] 
    string Description,
    
    // This is the key that won the war. It must match the server's output exactly.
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
