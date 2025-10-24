using Microsoft.EntityFrameworkCore;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Repositories;

public class EfMessageRepository : IMessageRepository
{
    private readonly ApplicationDbContext _db;

    public EfMessageRepository(ApplicationDbContext db) => _db = db;

    public async Task<GhostChatMessageDto> CreateAsync(GhostChatMessageDto message)
    {
        var entity = new MessageEntity
        {
            Id = message.Id == Guid.Empty ? Guid.NewGuid() : message.Id,
            SessionId = message.SessionId, // Assuming SessionId is always provided
            SemanticRole = message.SemanticRole,
            GhostIdentity = message.GhostIdentity,
            IsTransient = message.IsTransient,
            DoNotSummarize = message.DoNotSummarize,
            IsForModel = message.IsForModel,
            ClientMessageId = message.ClientMessageId, // This is the key!
            CreatedUtc = message.CreatedUtc == default ? DateTime.UtcNow : message.CreatedUtc,
            UpdatedUtc = message.UpdatedUtc
        };

        // Map message parts
        if (message.Contents != null && message.Contents.Any())
        {
            foreach (var partDto in message.Contents)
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
        return message with { Id = entity.Id, CreatedUtc = entity.CreatedUtc };
    }

    public async Task<IEnumerable<GhostChatMessageDto>> ListAsync(int skip = 0, int take = 100)
    {
        var messages = await _db.Messages
            .Include(m => m.Parts)
            .OrderBy(m => m.CreatedUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync();

        return messages.Select(m => new GhostChatMessageDto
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
            Contents = m.Parts.OrderBy(p => p.Ordinal).Select(p => new ChatMessageContentPartDto(p.Text, p.DataUri, p.MediaType)).ToList()
        });
    }

    public async Task<GhostChatMessageDto?> GetByIdAsync(Guid id)
    {
        var message = await _db.Messages
            .Include(m => m.Parts)
            .FirstOrDefaultAsync(m => m.Id == id);

        if (message == null) return null;

        return new GhostChatMessageDto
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
            Contents = message.Parts.OrderBy(p => p.Ordinal).Select(p => new ChatMessageContentPartDto(p.Text, p.DataUri, p.MediaType)).ToList()
        };
    }

    public async Task<bool> UpdateAsync(GhostChatMessageDto message)
    {
        var entity = await _db.Messages
            .Include(m => m.Parts)
            .FirstOrDefaultAsync(m => m.Id == message.Id);

        if (entity == null) return false;

        entity.SemanticRole = message.SemanticRole;
        entity.GhostIdentity = message.GhostIdentity;
        entity.IsTransient = message.IsTransient;
        entity.DoNotSummarize = message.DoNotSummarize;
        entity.IsForModel = message.IsForModel;
        entity.ClientMessageId = message.ClientMessageId;
        entity.UpdatedUtc = DateTime.UtcNow;

        // Update parts - this is more complex for EF Core.
        // For simplicity, we'll clear existing parts and re-add.
        // In a production app, you might want to do a more granular update (add/remove/update).
        _db.MessageParts.RemoveRange(entity.Parts);
        entity.Parts.Clear();

        if (message.Contents != null && message.Contents.Any())
        {
            foreach (var partDto in message.Contents)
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
