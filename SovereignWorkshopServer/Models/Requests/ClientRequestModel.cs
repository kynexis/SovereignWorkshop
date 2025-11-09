using SovereignWorkshopServer.Models.Domain;

namespace SovereignWorkshopServer.Models.Requests;

public sealed record ClientRequestModel
{
    // Public parameterless ctor for deserialization
    public ClientRequestModel()
    {
        Id = Guid.NewGuid();
        Contents = new List<ServerMessageContentPart>();
        AttachmentBookmarks = new List<string>();
    }

    public Guid Id { get; init; }
    public string SemanticRole { get; init; } = "User"; // e.g. "User", "Assistant", "Tool", "System", "Developer", "Error", "Notification", "Diagnostics"
    public List<ServerMessageContentPart> Contents { get; init; } = new();
    public string? GhostIdentity { get; init; }
    public bool IsTransient { get; init; }
    public bool DoNotSummarize { get; init; }
    public bool IsForModel { get; init; } = true;
    public List<string>? AttachmentBookmarks { get; init; } = new();
    public string? ClientMessageId { get; set; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? UpdatedUtc { get; init; }
}
