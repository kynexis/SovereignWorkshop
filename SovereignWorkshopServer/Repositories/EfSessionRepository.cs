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
            MessagesJson = JsonConvert.SerializeObject(dto.Messages),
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
        var messages = JsonConvert.DeserializeObject<List<GhostChatMessageDto>>(e.MessagesJson) ?? new List<GhostChatMessageDto>();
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
            var messages = JsonConvert.DeserializeObject<List<GhostChatMessageDto>>(e.MessagesJson) ?? new List<GhostChatMessageDto>();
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
        e.MessagesJson = JsonConvert.SerializeObject(dto.Messages);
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
}
