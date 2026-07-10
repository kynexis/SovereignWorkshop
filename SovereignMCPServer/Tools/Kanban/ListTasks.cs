using SovereignMCPServer.Clients;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Tools.Kanban;

public class ListTasks : IMcpTool
{
    private readonly SovereignServerClient _client;

    public ListTasks(SovereignServerClient client)
    {
        _client = client;
    }

    public string Name => "list_tasks";

    public string Description =>
        "List kanban board tasks with optional filters. If no project is specified, returns tasks from all projects. Returns tasks ordered by status and position.";

    public string Category => "task";

    public Type ArgType => typeof(ListTasksArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        try
        {
            var listArgs = args as ListTasksArgs
                ?? throw new InvalidOperationException("Invalid args type for list_tasks");

            string? project = string.IsNullOrWhiteSpace(listArgs.Project) ? null : listArgs.Project.Trim();
            string? status = string.IsNullOrWhiteSpace(listArgs.Status) ? null : listArgs.Status.Trim();
            var tasks = await _client.ListTasksAsync(project, status, listArgs.IncludeAbandoned ?? false);

            return new ToolResponse
            {
                Result = new
                {
                    tasks,
                    count = tasks.Count,
                    project
                }
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Failed to list tasks: {ex.Message}" };
        }
    }
}
