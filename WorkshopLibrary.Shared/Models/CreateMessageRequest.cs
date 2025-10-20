namespace WorkshopLibrary.Shared.Models;

public sealed record CreateMessageRequest
{
    public List<ChatMessageContentPartDto> Contents { get; init; } = new();
    public string? GhostIdentity { get; init; }
    public string SemanticRole { get; init; } = "User";
    public List<string>? AttachmentBookmarks { get; init; }
    public bool IsTransient { get; init; }
    public bool IsForModel { get; init; } = true;
    // Optional client-provided CreatedUtc; server will set one if not provided.
    public DateTime? CreatedUtc { get; init; }
}