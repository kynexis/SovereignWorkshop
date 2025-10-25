using SovereignWorkshopServer.Models; // Assuming ChatMessageContentPart is now in Models

namespace SovereignWorkshopServer.Models;

public sealed record GhostChatMessage
{
    // Public parameterless ctor for deserialization
    public GhostChatMessage()
    {
        Id = Guid.NewGuid();
        Contents = new List<ChatMessageContentPartDto>();
        AttachmentBookmarks = new List<string>();
    }

    public Guid Id { get; init; }
    public string SemanticRole { get; init; } = "User"; // e.g. "User", "Assistant", "System", "Tool"
    public List<ChatMessageContentPartDto> Contents { get; init; } = new();
    public string? GhostIdentity { get; init; }
    public bool IsTransient { get; init; }
    public bool IsSacred { get; init; }
    public bool IsForModel { get; init; } = true;
    public List<string> AttachmentBookmarks { get; init; } = new();
    public string? ClientMessageId { get; set; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime? UpdatedUtc { get; init; }
}
