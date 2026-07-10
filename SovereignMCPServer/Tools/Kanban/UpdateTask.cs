using SovereignMCPServer.Clients;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Tools.Kanban;

public class UpdateTask : IMcpTool
{
    private readonly SovereignServerClient _client;

    public UpdateTask(SovereignServerClient client)
    {
        _client = client;
    }

    public string Name => "update_task";

    public string Description =>
        "Update an existing task. Only provided fields will be modified. Use this to change status, priority, assignee, or any other task property. Labels should be an array of strings. The updated task is returned.";

    public string Category => "task";

    public Type ArgType => typeof(UpdateTaskArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        try
        {
            var updateArgs = args as UpdateTaskArgs
                ?? throw new InvalidOperationException("Invalid args type for update_task");

            if (string.IsNullOrWhiteSpace(updateArgs.Id))
                return new ToolResponse { Error = "Task ID is required" };

            var task = await _client.UpdateTaskAsync(
                updateArgs.Id.Trim(),
                NullIfEmpty(updateArgs.Title),
                NullIfEmpty(updateArgs.Description),
                NullIfEmpty(updateArgs.Status),
                NullIfEmpty(updateArgs.Priority),
                updateArgs.Labels,
                NullIfEmpty(updateArgs.Assignee),
                NullIfEmpty(updateArgs.Project));

            return new ToolResponse { Result = task };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Failed to update task: {ex.Message}" };
        }
    }

    static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
