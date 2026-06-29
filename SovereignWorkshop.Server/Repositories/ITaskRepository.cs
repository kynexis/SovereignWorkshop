using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Models;

namespace SovereignWorkshop.Server.Repositories;

public interface ITaskRepository
{
    Task<IEnumerable<TaskEntity>> ListAsync(string? project = null, string? status = null, bool includeAbandoned = false);
    Task<TaskEntity?> GetByIdAsync(Guid id);
    Task<TaskEntity> CreateAsync(TaskEntity task);
    Task<bool> UpdateAsync(Guid id, TaskUpdateDto dto);
    Task<bool> DeleteAsync(Guid id);
    Task<bool> ReorderAsync(Guid id, string status, int oldOrder, int newOrder);
}
