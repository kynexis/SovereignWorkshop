using System.Collections.Generic;

namespace SovereignWorkshopServer.Models.Requests;

public class LLMRequest
{
    public List<LLMMessage> History { get; set; } = new();

    // OpenAI Prompt Generation flags
    public float? Temperature { get; init; }
    public float? TopP { get; init; }
    public string? Verbosity { get; init; }
    public string? ReasoningEffort { get; set; } 
    public float? PresencePenalty { get; init; }
    public float? FrequencyPenalty { get; set; }
    public float? MaxCompletionTokens { get; set; }
    public bool? Stream { get; set; }
    public string[]? Stop { get; set; }
    public string[]? Modalities { get; set; }
    public Dictionary<string, string>? Metadata { get; set; }
    
    // Custom Prompt Generation flags
    public int? TopK { get; init; }
    
    // RAG-specific flags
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