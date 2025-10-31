using System.Collections.Generic;

namespace SovereignWorkshopServer.Models.Requests;

public class LLMRequest
{
    public List<LLMMessage> History { get; set; } = new();

    // AI Generation Settings
    public float? Temperature { get; init; }
    public float? TopP { get; init; }
    public int? TopK { get; init; }
    public float? PresencePenalty { get; init; }
    public float? FrequencyPenalty { get; set; }
    public double? MinRelevanceScore { get; set; }

    // Gemini Tooling flags
    public bool? UseGoogleSearch { get; set; }
    public bool? UseCodeExecution { get; init; }
    public bool? UseGrounding { get; init; }
    public bool? UseUrlContext { get; init; }
    public bool? UseComputerUse { get; init; }
    public bool? UseFileSearch { get; init; }
}

public class LLMMessage
{
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}