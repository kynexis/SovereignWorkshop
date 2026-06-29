using Microsoft.AspNetCore.SignalR;
using SovereignWorkshop.Server.Data.Entities;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Repositories;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
public class TasksController : ControllerBase
{
    private readonly ITaskRepository _repo;
    private readonly IHubContext<ChatHub> _hub;
    private readonly ILogger<TasksController> _logger;

    public TasksController(ITaskRepository repo, IHubContext<ChatHub> hub, ILogger<TasksController> logger)
    {
        _repo = repo;
        _hub = hub;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? project = null,
        [FromQuery] string? status = null,
        [FromQuery] bool includeAbandoned = false)
    {
        var tasks = await _repo.ListAsync(project, status, includeAbandoned);
        var result = tasks.Select(MapToDto);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var task = await _repo.GetByIdAsync(id);
        if (task == null) return NotFound();
        return Ok(MapToDto(task));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] TaskCreateDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Title))
            return BadRequest("Title is required.");

        var validStatuses = new[] { "backlog", "todo", "in_progress", "review", "done", "abandoned" };
        var status = validStatuses.Contains(dto.Status) ? dto.Status : "backlog";

        var validPriorities = new[] { "low", "medium", "high", "critical" };
        var priority = validPriorities.Contains(dto.Priority) ? dto.Priority : "medium";

        var entity = new TaskEntity
        {
            ProjectName = dto.ProjectName,
            Title = dto.Title.Trim(),
            Description = dto.Description,
            Status = status,
            Priority = priority,
            Labels = dto.Labels != null ? System.Text.Json.JsonSerializer.Serialize(dto.Labels) : null,
            Assignee = dto.Assignee,
        };

        var created = await _repo.CreateAsync(entity);
        await BroadcastAsync(created);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, MapToDto(created));
    }

    [HttpPatch("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] TaskUpdateDto dto)
    {
        var updated = await _repo.UpdateAsync(id, dto);
        if (!updated) return NotFound();

        var task = await _repo.GetByIdAsync(id);
        if (task != null)
            await BroadcastAsync(task);

        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var deleted = await _repo.DeleteAsync(id);
        if (!deleted) return NotFound();

        await _hub.Clients.All.SendAsync("TaskDeleted", id);
        return NoContent();
    }

    [HttpPost("{id:guid}/reorder")]
    public async Task<IActionResult> Reorder(Guid id, [FromBody] ReorderRequest req)
    {
        var ok = await _repo.ReorderAsync(id, req.Status, req.OldOrder, req.NewOrder);
        if (!ok) return NotFound();

        var task = await _repo.GetByIdAsync(id);
        if (task != null)
            await BroadcastAsync(task);

        return NoContent();
    }

    private static TaskDto MapToDto(TaskEntity e)
    {
        string[]? labels = null;
        if (!string.IsNullOrWhiteSpace(e.Labels))
        {
            try
            {
                labels = System.Text.Json.JsonSerializer.Deserialize<string[]>(e.Labels);
            }
            catch
            {
                // Corrupt JSON — leave null
            }
        }

        return new TaskDto(
            e.Id, e.ProjectName, e.Title, e.Description,
            e.Status, e.Priority, labels, e.Assignee,
            e.Order, e.CreatedUtc, e.UpdatedUtc
        );
    }

    private async Task BroadcastAsync(TaskEntity task)
    {
        try
        {
            await _hub.Clients.All.SendAsync("TaskUpdated", MapToDto(task));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to broadcast TaskUpdated for task {TaskId}", task.Id);
        }
    }

    public sealed record ReorderRequest(string Status, int OldOrder, int NewOrder);
}
