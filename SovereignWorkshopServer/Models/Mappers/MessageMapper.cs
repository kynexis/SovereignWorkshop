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

    // New: build a ServerMessage for persistence from a CreateMessageRequest and processed content parts.
    // processedContents should already have AttachmentId populated for saved attachments (if any).
            public static ServerMessage FromCreateMessageRequest(
            CreateMessageRequest req,
            Guid sessionId,
            List<ServerMessageContentPart> processedContents,
            string? clientMessageId = null)
        {
            if (req == null) throw new ArgumentNullException(nameof(req));
            if (processedContents == null) processedContents = new List<ServerMessageContentPart>();
    
            return new ServerMessage
            {
                Id = Guid.NewGuid(),
                SessionId = sessionId,
                SemanticRole = string.IsNullOrWhiteSpace(req.SemanticRole) ? "User" : req.SemanticRole,
                Contents = processedContents,
                GhostIdentity = req.GhostIdentity,
                IsTransient = req.IsTransient,
                DoNotSummarize = req.DoNotSummarize,
                IsForModel = req.IsForModel,
                AttachmentBookmarks = req.AttachmentBookmarks != null ? new List<string>(req.AttachmentBookmarks) : null,
                ClientMessageId = string.IsNullOrWhiteSpace(clientMessageId) ? req.ClientMessageId : clientMessageId,
                CreatedUtc = req.CreatedUtc ?? DateTime.UtcNow
            };
        }
    
            public static string ToLlmRole(string semanticRole)
            {
                return semanticRole.ToLowerInvariant() switch
                {
                    "assistant" => "assistant",
                    "system" => "developer",
                    _ => "user" // Default for User, Tool, etc.
                };
            }    }