using Microsoft.VisualBasic;
using SovereignWorkshopServer.Models.Domain;

namespace SovereignWorkshopServer.Models.Requests;

public sealed record CreateMessageRequest
{
    // Generic message properties for all message types
    public List<ServerMessageContentPart> Contents { get; init; } = new();
    public string? GhostIdentity { get; init; }
    public string? SystemInstructions { get; init; }
    public string SemanticRole { get; init; } = "User";
    public List<string>? AttachmentBookmarks { get; init; }
    public bool IsTransient { get; init; }
    public bool IsForModel { get; init; } = true;
    public bool DoNotSummarize { get; init; }
    public string? ClientMessageId { get; set; }
    public DateTime? CreatedUtc { get; init; }
    public string? SessionId { get; init; }
    
    /* TODO: Add support for other generation settings already on the client side ControlPanel UI
             E.G. PresencePenalty, FrequencyPenalty, MinRelevanceScore, MaxTokens, etc.
             All of these settings should be persisted in the SessionEntity. (Specific Tool/Permission settings not persisted in the Database)
             Possibly creating a relationship between an LLMSettingsEntity and the SessionEntity.*/

    // OpenAI Prompt Generation flags
    public float? Temperature { get; init; } // 0 to 2
    public float? TopP { get; init; } // 0 to 1
    public string? Verbosity { get; init; } // "low", "medium", "high"
    public string? ReasoningEffort { get; set; } // "low", "medium", "high"
    public float? PresencePenalty { get; init; } // -2 to 2
    public float? FrequencyPenalty { get; set; } // -2 to 2
    public float? MaxCompletionTokens { get; set; } // Determined by Context Window
    public bool? Stream { get; set; } // Stream Responses
    public string[]? Stop { get; set; } // Stop Sequences (Max 4)
    public string[]? Modalities { get; set; } // "text", "image", "audio", "video"
    /// <summary>
    /// Set of 16 key-value pairs that can be attached to an object.
    /// Keys are strings with a maximum length of 64 characters. Values are strings with a maximum length of 512 characters.
    /// </summary>
    public Dictionary<string, string>? Metadata { get; set; }
    
    
    // Custom Prompt Generation flags
    public int? TopK { get; init; } // 0 to 1
    
    // RAG-specific flags
    public double? MinRelevanceScore { get; set; } // 0 to 1

    // Gemini Tooling flags
    public bool? UseGoogleSearch { get; set; }
    public bool? UseCodeExecution { get; init; }
    public bool? UseGrounding { get; init; }
    public bool? UseUrlContext { get; init; }
    public bool? UseComputerUse { get; init; }
    public bool? UseFileSearch { get; init; }
}
