using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Repositories;

public interface IMessageRepository
{
    Task<ServerMessage> CreateAsync(ServerMessage serverMessage);
    Task<IEnumerable<ServerMessage>> ListAsync(int skip = 0, int take = 100);
    Task<ServerMessage?> GetByIdAsync(Guid id);
    Task<bool> UpdateAsync(ServerMessage serverMessage);
    Task<bool> DeleteAsync(Guid id);
    Task<int> CountAsync();
}