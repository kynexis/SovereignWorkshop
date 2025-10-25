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
    
}
