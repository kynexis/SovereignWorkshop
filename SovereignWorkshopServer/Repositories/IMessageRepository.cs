using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Repositories;

public interface IMessageRepository
{
    Task<GhostChatMessageDto> CreateAsync(GhostChatMessageDto message);
    Task<IEnumerable<GhostChatMessageDto>> ListAsync(int skip = 0, int take = 100);
    Task<GhostChatMessageDto?> GetByIdAsync(Guid id);
    Task<bool> UpdateAsync(GhostChatMessageDto message);
    Task<bool> DeleteAsync(Guid id);
    Task<int> CountAsync();
}