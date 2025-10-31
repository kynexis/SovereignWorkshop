using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;

namespace SovereignWorkshopServer.Models.Mappers;

// Replaced the record-based mapper with a static mapper class that provides explicit
// static mapping methods between ClientRequestModel (request) and ServerMessage (domain).
public static class MessageMapper
{
    // Map from ClientRequestModel -> ServerMessage
    public static ServerMessage ToServerMessage(ClientRequestModel m) =>
        new()
        {
            Id = m.Id,
            SemanticRole = m.SemanticRole,
            Contents = m.Contents.Select(p => new ServerMessageContentPart(p.Text, p.DataUri, p.MediaType)).ToList(),
            GhostIdentity = m.GhostIdentity,
            IsTransient = m.IsTransient,
            DoNotSummarize = m.DoNotSummarize,
            IsForModel = m.IsForModel,
            AttachmentBookmarks = m.AttachmentBookmarks != null ? new List<string>(m.AttachmentBookmarks) : null,
            ClientMessageId = m.ClientMessageId,
            CreatedUtc = m.CreatedUtc,
            UpdatedUtc = m.UpdatedUtc
        };

    // Map from ServerMessage -> ClientRequestModel
    public static ClientRequestModel ToClientMessage(ServerMessage s)
    {
        return new ClientRequestModel
        {
            // preserve Id if present otherwise ClientRequestModel ctor already sets a new Guid
            Id = s.Id != Guid.Empty ? s.Id : Guid.NewGuid(),
            SemanticRole = s.SemanticRole ?? "User",
            Contents = s.Contents?.Select(c => new ServerMessageContentPart(c.Text, c.DataUri, c.MediaType)).ToList()
                       ?? new List<ServerMessageContentPart>(),
            GhostIdentity = s.GhostIdentity,
            IsTransient = s.IsTransient,
            DoNotSummarize = s.DoNotSummarize,
            IsForModel = s.IsForModel,
            AttachmentBookmarks = s.AttachmentBookmarks != null ? new List<string>(s.AttachmentBookmarks) : new List<string>(),
            ClientMessageId = s.ClientMessageId,
            CreatedUtc = s.CreatedUtc == default ? DateTime.UtcNow : s.CreatedUtc,
            UpdatedUtc = s.UpdatedUtc
        };
    }
}
