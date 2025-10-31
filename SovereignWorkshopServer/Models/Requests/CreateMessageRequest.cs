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

    // AI Generation Settings
    public float? Temperature { get; init; }
    public float? TopP { get; init; }
    /* TODO: Add support for other generation settings already on the client side ControlPanel UI
             E.G. TopK, PresencePenalty, FrequencyPenalty, MinRelevanceScore, MaxTokens, etc. 
             All of these settings should be persisted in the SessionEntity. (Specific Tool/Permission settings not persisted in the Database)
             Possibly creating a relationship between an LLMSettingsEntity and the SessionEntity.*/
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
