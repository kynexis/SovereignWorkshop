using Microsoft.EntityFrameworkCore;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Models.Domain;

namespace SovereignWorkshopServer.Repositories;

public class EfMessageRepository : IMessageRepository
{
    private readonly ApplicationDbContext _db;

    public EfMessageRepository(ApplicationDbContext db) => _db = db;

    public async Task<ServerMessage> CreateAsync(ServerMessage serverMessage)
    {
        var entity = new MessageEntity
        {
            Id = serverMessage.Id == Guid.Empty ? Guid.NewGuid() : serverMessage.Id,
            SessionId = serverMessage.SessionId, // Assuming SessionId is always provided
            SemanticRole = serverMessage.SemanticRole,
            GhostIdentity = serverMessage.GhostIdentity,
            IsTransient = serverMessage.IsTransient,
            DoNotSummarize = serverMessage.DoNotSummarize,
            IsForModel = serverMessage.IsForModel,
            ClientMessageId = serverMessage.ClientMessageId, // This is the key!
            CreatedUtc = serverMessage.CreatedUtc == default ? DateTime.UtcNow : serverMessage.CreatedUtc,
            UpdatedUtc = serverMessage.UpdatedUtc
        };

        // Map serverMessage parts
        if (serverMessage.Contents != null && serverMessage.Contents.Any())
        {
            foreach (var partDto in serverMessage.Contents)
            {
                entity.Parts.Add(new MessagePartEntity
                {
                    Id = Guid.NewGuid(),
                    MessageId = entity.Id,
                    Text = partDto.Text,
                    DataUri = partDto.DataUri,
                    MediaType = partDto.MediaType,
                    Ordinal = entity.Parts.Count // Assign ordinal based on current count
                });
            }
        }

        _db.Messages.Add(entity);
        await _db.SaveChangesAsync();

        // Return the created DTO, ensuring the ID is set from the entity
        return serverMessage with { Id = entity.Id, CreatedUtc = entity.CreatedUtc };
    }

    public async Task<IEnumerable<ServerMessage>> ListAsync(int skip = 0, int take = 100)
    {
        var messages = await _db.Messages
            .Include(m => m.Parts)
            .OrderBy(m => m.CreatedUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync();

        return messages.Select(m => new ServerMessage
        {
            Id = m.Id,
            SessionId = m.SessionId,
            SemanticRole = m.SemanticRole,
            GhostIdentity = m.GhostIdentity,
            IsTransient = m.IsTransient,
            DoNotSummarize = m.DoNotSummarize,
            IsForModel = m.IsForModel,
            ClientMessageId = m.ClientMessageId,
            CreatedUtc = m.CreatedUtc,
            UpdatedUtc = m.UpdatedUtc,
            Contents = m.Parts.OrderBy(p => p.Ordinal).Select(p => new ServerMessageContentPart(p.Text, p.DataUri, p.MediaType)).ToList()
        });
    }

    public async Task<ServerMessage?> GetByIdAsync(Guid id)
    {
        var message = await _db.Messages
            .Include(m => m.Parts)
            .FirstOrDefaultAsync(m => m.Id == id);

        if (message == null) return null;

        return new ServerMessage
        {
            Id = message.Id,
            SessionId = message.SessionId,
            SemanticRole = message.SemanticRole,
            GhostIdentity = message.GhostIdentity,
            IsTransient = message.IsTransient,
            DoNotSummarize = message.DoNotSummarize,
            IsForModel = message.IsForModel,
            ClientMessageId = message.ClientMessageId,
            CreatedUtc = message.CreatedUtc,
            UpdatedUtc = message.UpdatedUtc,
            Contents = message.Parts.OrderBy(p => p.Ordinal).Select(p => new ServerMessageContentPart(p.Text, p.DataUri, p.MediaType)).ToList()
        };
    }

    public async Task<bool> UpdateAsync(ServerMessage serverMessage)
    {
        var entity = await _db.Messages
            .Include(m => m.Parts)
            .FirstOrDefaultAsync(m => m.Id == serverMessage.Id);

        if (entity == null) return false;

        entity.SemanticRole = serverMessage.SemanticRole;
        entity.GhostIdentity = serverMessage.GhostIdentity;
        entity.IsTransient = serverMessage.IsTransient;
        entity.DoNotSummarize = serverMessage.DoNotSummarize;
        entity.IsForModel = serverMessage.IsForModel;
        entity.ClientMessageId = serverMessage.ClientMessageId;
        entity.UpdatedUtc = DateTime.UtcNow;

        // Update parts - this is more complex for EF Core.
        // For simplicity, we'll clear existing parts and re-add.
        // In a production app, you might want to do a more granular update (add/remove/update).
        _db.MessageParts.RemoveRange(entity.Parts);
        entity.Parts.Clear();

        if (serverMessage.Contents != null && serverMessage.Contents.Any())
        {
            foreach (var partDto in serverMessage.Contents)
            {
                entity.Parts.Add(new MessagePartEntity
                {
                    Id = Guid.NewGuid(),
                    MessageId = entity.Id,
                    Text = partDto.Text,
                    DataUri = partDto.DataUri,
                    MediaType = partDto.MediaType,
                    Ordinal = entity.Parts.Count
                });
            }
        }

        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        var entity = await _db.Messages.FindAsync(id);
        if (entity == null) return false;

        _db.Messages.Remove(entity);
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<int> CountAsync()
    {
        return await _db.Messages.CountAsync();
    }
}
