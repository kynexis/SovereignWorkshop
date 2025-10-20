using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WorkshopLibrary.Shared.Models;

namespace SovereignWorkshopServer.Repositories;

public interface ISessionRepository
{
    Task<SessionEntityDto> CreateAsync(SessionDataDto dto);
    Task<SessionEntityDto?> GetByIdAsync(Guid id);
    Task<IEnumerable<SessionEntityDto>> ListAsync(int skip = 0, int take = 100);
    Task<bool> DeleteAsync(Guid id);
    Task<bool> UpdateAsync(Guid id, SessionDataDto dto);
}

// Small DTO used between controller and repo to avoid exposing EF types externally.
public sealed record SessionEntityDto(Guid Id, string? Name, DateTime CreatedUtc, DateTime? UpdatedUtc, SessionData SessionData);