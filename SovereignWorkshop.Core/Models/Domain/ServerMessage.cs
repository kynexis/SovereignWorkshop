namespace SovereignWorkshop.Core.Models.Domain;

public sealed record ServerMessage
{
    public Guid Id { get; init; }
    public Guid SessionId { get; init; }
    public string SemanticRole { get; init; } = "User";
    public List<ServerMessageContentPart> Contents { get; init; } = new();
    public string? GhostIdentity { get; init; }
    public bool IsTransient { get; init; }
    public bool DoNotSummarize { get; init; }
    public bool IsForModel { get; init; } = true;
    public List<string>? AttachmentBookmarks { get; init; }
    public string? ClientMessageId { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? UpdatedUtc { get; init; }
    public bool IsArchived { get; set; }
    public bool IsCompacted { get; set; }

}
