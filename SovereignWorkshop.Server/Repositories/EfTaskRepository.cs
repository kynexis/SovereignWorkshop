using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Models;

namespace SovereignWorkshop.Server.Repositories;

public class EfTaskRepository : ITaskRepository
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<EfTaskRepository> _logger;

    public EfTaskRepository(ApplicationDbContext db, ILogger<EfTaskRepository> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<IEnumerable<TaskEntity>> ListAsync(string? project = null, string? status = null, bool includeAbandoned = false)
    {
        var q = _db.Tasks.AsQueryable();

        if (!string.IsNullOrWhiteSpace(project))
        {
            q = q.Where(t => t.ProjectName == project);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            q = q.Where(t => t.Status == status);
        }

        if (!includeAbandoned)
        {
            q = q.Where(t => t.Status != "abandoned");
        }

        return await q.OrderBy(t => t.Status).ThenBy(t => t.Order).ToListAsync();
    }

    public async Task<TaskEntity?> GetByIdAsync(Guid id)
    {
        return await _db.Tasks.FindAsync(id);
    }

    public async Task<TaskEntity> CreateAsync(TaskEntity task)
    {
        // Auto-assign order: append after existing items in the same status
        var maxOrder = await _db.Tasks
            .Where(t => t.Status == task.Status)
            .MaxAsync(t => (int?)t.Order) ?? -1;
        task.Order = maxOrder + 1;
        task.CreatedUtc = DateTime.UtcNow;
        task.UpdatedUtc = DateTime.UtcNow;

        _db.Tasks.Add(task);
        await _db.SaveChangesAsync();
        return task;
    }

    public async Task<bool> UpdateAsync(Guid id, TaskUpdateDto dto)
    {
        var task = await _db.Tasks.FindAsync(id);
        if (task == null) return false;

        var oldStatus = task.Status;

        if (dto.Title != null) task.Title = dto.Title;
        if (dto.Description != null) task.Description = dto.Description;
        if (dto.Status != null) task.Status = dto.Status;
        if (dto.Priority != null) task.Priority = dto.Priority;
        if (dto.Labels != null) task.Labels = System.Text.Json.JsonSerializer.Serialize(dto.Labels);
        if (dto.Assignee != null) task.Assignee = dto.Assignee;
        if (dto.ProjectName != null) task.ProjectName = dto.ProjectName;

        // If status changed, need to reorder: remove gap from old column, place at end of new column
        if (dto.Status != null && dto.Status != oldStatus)
        {
            // Fill the gap left in old column
            await _db.Tasks
                .Where(t => t.Status == oldStatus && t.Order > task.Order)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.Order, x => x.Order - 1));

            // Place at end of new column
            var maxNewOrder = await _db.Tasks
                .Where(t => t.Status == dto.Status && t.Id != id)
                .MaxAsync(t => (int?)t.Order) ?? -1;
            task.Order = maxNewOrder + 1;
        }
        else if (dto.Order != null)
        {
            task.Order = dto.Order.Value;
        }

        task.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        var task = await _db.Tasks.FindAsync(id);
        if (task == null) return false;

        var status = task.Status;
        var order = task.Order;

        _db.Tasks.Remove(task);
        await _db.SaveChangesAsync();

        // Close the gap left by deletion
        await _db.Tasks
            .Where(t => t.Status == status && t.Order > order)
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.Order, x => x.Order - 1));

        return true;
    }

    public async Task<bool> ReorderAsync(Guid id, string status, int oldOrder, int newOrder)
    {
        var task = await _db.Tasks.FindAsync(id);
        if (task == null) return false;
        if (task.Status != status) return false;

        if (oldOrder == newOrder) return true;

        if (newOrder < oldOrder)
        {
            // Moving up: shift items [newOrder, oldOrder) down by 1
            await _db.Tasks
                .Where(t => t.Status == status && t.Order >= newOrder && t.Order < oldOrder)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.Order, x => x.Order + 1));
        }
        else
        {
            // Moving down: shift items (oldOrder, newOrder] up by 1
            await _db.Tasks
                .Where(t => t.Status == status && t.Order > oldOrder && t.Order <= newOrder)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.Order, x => x.Order - 1));
        }

        task.Order = newOrder;
        task.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }
}
