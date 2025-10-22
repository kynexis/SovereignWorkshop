using Microsoft.EntityFrameworkCore;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Repositories;

public class EfSessionRepository : ISessionRepository
{
    private readonly ApplicationDbContext _db;
    public EfSessionRepository(ApplicationDbContext db) => _db = db;

    public async Task<SessionEntityDto> CreateAsync(SessionDataDto dto)
    {
        var entity = new SessionEntity
        {
            Id = dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
            Name = dto.Name,
            CreatedUtc = dto.CreatedUtc == default ? DateTime.UtcNow : dto.CreatedUtc,
            UpdatedUtc = dto.UpdatedUtc,
            GenesisBlockContent = dto.GenesisBlockContent,
            GenesisBlockFileName = dto.GenesisBlockFileName,
            CurrentGhostIdentity = dto.CurrentGhostIdentity,
            Temperature = dto.Temperature,
            TopP = dto.TopP,
            SelectedModel = dto.SelectedModel ?? string.Empty
        };

        _db.Sessions.Add(entity);
        await _db.SaveChangesAsync();
        return new SessionEntityDto(entity.Id, entity.Name, entity.CreatedUtc, entity.UpdatedUtc, dto);
    }

    public async Task<SessionEntityDto?> GetByIdAsync(Guid id)
    {
        var e = await _db.Sessions.FindAsync(id);
        if (e == null) return null;

        // Load messages from the new Messages / MessageParts tables (authoritative).
        var messages = new List<GhostChatMessageDto>();

        var rows = await _db.Messages
            .Where(m => m.SessionId == id)
            .OrderBy(m => m.CreatedUtc)
            .Select(m => new
            {
                m.Id,
                m.SemanticRole,
                m.GhostIdentity,
                m.IsTransient,
                m.IsSacred,
                m.IsForModel,
                m.ClientMessageId,
                m.CreatedUtc,
                Parts = m.Parts.OrderBy(p => p.Ordinal).Select(p => new { p.Text, p.DataUri, p.MediaType }).ToList()
            }).ToListAsync();

        foreach (var r in rows)
        {
            var parts = r.Parts.Select(p => new ChatMessageContentPartDto(p.Text, p.DataUri, p.MediaType)).ToList();
            messages.Add(new GhostChatMessageDto
            {
                Id = r.Id,
                SemanticRole = r.SemanticRole,
                Contents = parts,
                GhostIdentity = r.GhostIdentity,
                IsTransient = r.IsTransient,
                IsSacred = r.IsSacred,
                IsForModel = r.IsForModel,
                ClientMessageId = r.ClientMessageId,
                CreatedUtc = r.CreatedUtc
            });
        }


        var sessionData = new SessionDataDto
        {
            Messages = messages,
            GenesisBlockContent = e.GenesisBlockContent,
            GenesisBlockFileName = e.GenesisBlockFileName,
            CurrentGhostIdentity = e.CurrentGhostIdentity,
            Temperature = e.Temperature,
            TopP = e.TopP,
            SelectedModel = e.SelectedModel
        };
        return new SessionEntityDto(e.Id, e.Name, e.CreatedUtc, e.UpdatedUtc, sessionData);
    }

    public async Task<IEnumerable<SessionEntityDto>> ListAsync(int skip = 0, int take = 100)
    {
        var q = await _db.Sessions.OrderByDescending(s => s.CreatedUtc).Skip(skip).Take(take).ToListAsync();
        return q.Select(e =>
        {
            // Robustly handle multiple possible JSON shapes stored in MessagesJson:
            // - an array of GhostChatMessageDto
            // - an object with a "Messages" property containing the array
            // - a single message object
            var messages = new List<GhostChatMessageDto>();
            if (!string.IsNullOrWhiteSpace(e.MessagesJson))
            {
                try
                {
                    var token = JToken.Parse(e.MessagesJson);
                    if (token.Type == JTokenType.Array)
                    {
                        messages = token.ToObject<List<GhostChatMessageDto>>() ?? new List<GhostChatMessageDto>();
                    }
                    else if (token.Type == JTokenType.Object)
                    {
                        var obj = (JObject)token;
                        // If wrapper contains "Messages" array, use it.
                        if (obj.TryGetValue("Messages", StringComparison.OrdinalIgnoreCase, out var inner) &&
                            inner.Type == JTokenType.Array)
                        {
                            messages = inner.ToObject<List<GhostChatMessageDto>>() ?? new List<GhostChatMessageDto>();
                        }
                        else
                        {
                            // Attempt to deserialize the object as a single message or dictionary of messages.
                            try
                            {
                                var single = token.ToObject<GhostChatMessageDto>();
                                if (single != null) messages.Add(single);
                            }
                            catch
                            {
                                // Fallback: try to find a property that looks like messages
                                // (best-effort, but avoid throwing).
                            }
                        }
                    }
                }
                catch
                {
                    // ignore and leave messages empty on parse error
                }
            }

            var sessionData = new SessionDataDto
            {
                Messages = messages,
                GenesisBlockContent = e.GenesisBlockContent,
                GenesisBlockFileName = e.GenesisBlockFileName,
                CurrentGhostIdentity = e.CurrentGhostIdentity,
                Temperature = e.Temperature,
                TopP = e.TopP,
                SelectedModel = e.SelectedModel
            };
            return new SessionEntityDto(e.Id, e.Name, e.CreatedUtc, e.UpdatedUtc, sessionData);
        });
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        var e = await _db.Sessions.FindAsync(id);
        if (e == null) return false;
        _db.Sessions.Remove(e);
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> UpdateAsync(Guid id, SessionDataDto dto)
    {
        var e = await _db.Sessions.FindAsync(id);
        if (e == null) return false;
        e.UpdatedUtc = DateTime.UtcNow;
        e.Name = dto.Name;
        e.GenesisBlockContent = dto.GenesisBlockContent;
        e.GenesisBlockFileName = dto.GenesisBlockFileName;
        e.CurrentGhostIdentity = dto.CurrentGhostIdentity;
        e.Temperature = dto.Temperature;
        e.TopP = dto.TopP;
        e.SelectedModel = dto.SelectedModel ?? string.Empty;
        await _db.SaveChangesAsync();
        return true;
    }

    // Efficient append: deserialize existing messages, append the single message, reserialize.
    // This is cheaper in practice than building the whole SessionDataDto on the controller side.
    public async Task<bool> AppendMessageAsync(Guid sessionId, GhostChatMessageDto message)
    {
        // Ensure session exists
        var session = await _db.Sessions.FindAsync(sessionId);
        if (session == null) return false;

        // Create MessageEntity (append-only)
        var msgEntity = new MessageEntity
        {
            Id = message.Id == Guid.Empty ? Guid.NewGuid() : message.Id,
            SessionId = sessionId,
            SemanticRole = message.SemanticRole ?? "other",
            GhostIdentity = message.GhostIdentity,
            IsTransient = message.IsTransient,
            IsSacred = message.IsSacred,
            IsForModel = message.IsForModel,
            ClientMessageId = message.ClientMessageId,
            CreatedUtc = message.CreatedUtc == default ? DateTime.UtcNow : message.CreatedUtc
        };

        // Add part rows if present
        if (message.Contents != null && message.Contents.Count > 0)
        {
            for (int i = 0; i < message.Contents.Count; i++)
            {
                var p = message.Contents[i];
                var part = new MessagePartEntity
                {
                    Id = Guid.NewGuid(),
                    MessageId = msgEntity.Id,
                    Text = p.Text,
                    DataUri = p.DataUri,
                    MediaType = p.MediaType,
                    Ordinal = i
                };
                msgEntity.Parts.Add(part);
                _db.MessageParts.Add(part);
            }
        }

        _db.Messages.Add(msgEntity);

        // Optionally update Sessions.UpdatedUtc for convenience (do not rewrite MessagesJson here).
        session.UpdatedUtc = DateTime.UtcNow;

        await _db.SaveChangesAsync();
        return true;
    }
}