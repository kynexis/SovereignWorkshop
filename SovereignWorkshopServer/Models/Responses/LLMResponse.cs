namespace SovereignWorkshopServer.Models.Responses;

public class LLMResponse
{
    public string Content { get; set; } = string.Empty;

    // Optional metadata returned from adapters (response id, model version, finish reasons, etc.)
    public Dictionary<string, string>? Metadata { get; set; }

    // Optional token usage / count reported by adapter
    public int? TokenCount { get; set; }
}

