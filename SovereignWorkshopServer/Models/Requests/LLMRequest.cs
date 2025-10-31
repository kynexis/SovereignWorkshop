using System.Collections.Generic;

namespace SovereignWorkshopServer.Models.Requests;

public class LLMRequest
{
    public List<LLMMessage> History { get; set; } = new();
    public float? Temperature { get; init; }
    public float? TopP { get; init; }
    public int? TopK { get; init; }
    public float? PresencePenalty { get; init; }
    public float? FrequencyPenalty { get; set; }
    public double? MinRelevanceScore { get; set; }
    // Add other request parameters like temperature, etc. here as needed
}

public class LLMMessage
{
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}