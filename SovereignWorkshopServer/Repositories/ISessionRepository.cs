using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Repositories;

public interface ISessionRepository
{
    Task<SessionEntityDto> CreateAsync(SessionInternalDto dto);
    Task<SessionEntityDto?> GetByIdAsync(Guid id);
    Task<IEnumerable<SessionEntityDto>> ListAsync(int skip = 0, int take = 100);
    Task<bool> DeleteAsync(Guid id);
    Task<bool> UpdateAsync(Guid id, string newName); // Modified signature

    // Append a single message to the session in an append-only way.
    // Returns true if the append succeeded.
    Task<bool> AppendMessageAsync(Guid sessionId, GhostChatMessageDto message);
}

// Small DTO used between controller and repo to avoid exposing EF types externally.
public sealed record SessionEntityDto(Guid Id, string? Name, DateTime CreatedUtc, DateTime? UpdatedUtc, string? CodexCollectionName, SessionInternalDto SessionData);
