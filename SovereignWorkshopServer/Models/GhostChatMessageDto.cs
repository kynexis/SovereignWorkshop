using System.ComponentModel.DataAnnotations.Schema;

namespace SovereignWorkshopServer.Models;

// DTO used by API clients (frontend). Contains serializable primitives only.
public sealed record GhostChatMessageDto
{
    public Guid Id { get; init; }
    public Guid SessionId { get; init; }
    public string SemanticRole { get; init; } = "User";
    public List<ChatMessageContentPartDto> Contents { get; init; } = new();
    public string? GhostIdentity { get; init; }
    public bool IsTransient { get; init; }
    public bool DoNotSummarize { get; init; }
    public bool IsForModel { get; init; } = true;
    public List<string>? AttachmentBookmarks { get; init; }
    public string? ClientMessageId { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? UpdatedUtc { get; init; }

    // Map from model -> dto
    public static GhostChatMessageDto FromModel(GhostChatMessage m) =>
        new()
        {
            Id = m.Id,
            SemanticRole = m.SemanticRole,
            Contents = m.Contents.Select(p => new ChatMessageContentPartDto(p.Text, p.DataUri, p.MediaType)).ToList(),
            GhostIdentity = m.GhostIdentity,
            IsTransient = m.IsTransient,
            DoNotSummarize = m.IsSacred,
            IsForModel = m.IsForModel,
            AttachmentBookmarks = m.AttachmentBookmarks != null ? new List<string>(m.AttachmentBookmarks) : null,
            ClientMessageId = m.ClientMessageId,
            CreatedUtc = m.CreatedUtc,
            UpdatedUtc = m.UpdatedUtc
        };

    // Map from dto -> model
    public GhostChatMessage ToModel()
    {
        return new GhostChatMessage
        {
            Id = Id != Guid.Empty ? Id : Guid.NewGuid(),
            SemanticRole = SemanticRole ?? "User",
            Contents = Contents?.Select(c => new ChatMessageContentPart(c.Text, c.DataUri, c.MediaType)).ToList()
                       ?? new List<ChatMessageContentPart>(),
            GhostIdentity = GhostIdentity,
            IsTransient = IsTransient,
            IsSacred = DoNotSummarize,
            IsForModel = IsForModel,
            AttachmentBookmarks = AttachmentBookmarks != null ? new List<string>(AttachmentBookmarks) : new List<string>(),
            ClientMessageId = ClientMessageId,
            CreatedUtc = CreatedUtc == default ? DateTime.UtcNow : CreatedUtc,
            UpdatedUtc = UpdatedUtc
        };
    }
}

public sealed record ChatMessageContentPartDto(string? Text, string? DataUri = null, string? MediaType = null);
