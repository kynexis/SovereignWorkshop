using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;
using WorkshopLibrary.Shared.Models;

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
            MessagesJson = JsonConvert.SerializeObject(dto.SessionData),
            GenesisBlockContent = dto.SessionData.GenesisBlockContent,
            GenesisBlockFileName = dto.SessionData.GenesisBlockFileName,
            CurrentGhostIdentity = dto.SessionData.CurrentGhostIdentity,
            Temperature = dto.SessionData.Temperature,
            TopP = dto.SessionData.TopP,
            SelectedModel = dto.SessionData.SelectedModel ?? string.Empty
        };

        _db.Sessions.Add(entity);
        await _db.SaveChangesAsync();
        return new SessionEntityDto(entity.Id, entity.Name, entity.CreatedUtc, entity.UpdatedUtc, dto.SessionData);
    }

    public async Task<SessionEntityDto?> GetByIdAsync(Guid id)
    {
        var e = await _db.Sessions.FindAsync(id);
        if (e == null) return null;
        var sd = JsonConvert.DeserializeObject<SessionData>(e.MessagesJson) ?? new SessionData();
        return new SessionEntityDto(e.Id, e.Name, e.CreatedUtc, e.UpdatedUtc, sd);
    }

    public async Task<IEnumerable<SessionEntityDto>> ListAsync(int skip = 0, int take = 100)
    {
        var q = await _db.Sessions.OrderByDescending(s => s.CreatedUtc).Skip(skip).Take(take).ToListAsync();
        return q.Select(e =>
        {
            var sd = JsonConvert.DeserializeObject<SessionData>(e.MessagesJson) ?? new SessionData();
            return new SessionEntityDto(e.Id, e.Name, e.CreatedUtc, e.UpdatedUtc, sd);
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
        e.MessagesJson = JsonConvert.SerializeObject(dto.SessionData);
        e.UpdatedUtc = DateTime.UtcNow;
        e.Name = dto.Name;
        e.GenesisBlockContent = dto.SessionData.GenesisBlockContent;
        e.GenesisBlockFileName = dto.SessionData.GenesisBlockFileName;
        e.CurrentGhostIdentity = dto.SessionData.CurrentGhostIdentity;
        e.Temperature = dto.SessionData.Temperature;
        e.TopP = dto.SessionData.TopP;
        e.SelectedModel = dto.SessionData.SelectedModel ?? string.Empty;
        await _db.SaveChangesAsync();
        return true;
    }
}