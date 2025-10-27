namespace SovereignWorkshopServer.Models;

public sealed record CreateMessageRequest
{
    public List<ChatMessageContentPartDto> Contents { get; init; } = new();
    public string? GhostIdentity { get; init; }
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
    public int? TopK { get; init; }
    public float? PresencePenalty { get; init; }
    public float? FrequencyPenalty { get; set; }
    public double? MinRelevanceScore { get; set; }

    // Tooling flags
    public bool? UseGoogleSearch { get; set; }
    public bool? UseCodeExecution { get; init; }
    public bool? UseGrounding { get; init; }
    public string? SelectedModel { get; init; }

    // New Tool Flags
    public bool? UseUrlContext { get; init; }
    public bool? UseComputerUse { get; init; }
    public bool? UseFileSearch { get; init; }
}
