using SovereignMCPServer.Clients;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Tools.Kanban;

public class ListTasks : IMcpTool
{
    private readonly SovereignServerClient _client;
    private readonly string _defaultProject;

    public ListTasks(SovereignServerClient client, string defaultProject)
    {
        _client = client;
        _defaultProject = defaultProject;
    }

    public string Name => "list_tasks";

    public string Description =>
        "List kanban board tasks with optional filters. If no project is specified, defaults to the configured project name. Returns tasks ordered by status and position.";

    public string Category => "task";

    public Type ArgType => typeof(ListTasksArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        try
        {
            var listArgs = args as ListTasksArgs
                ?? throw new InvalidOperationException("Invalid args type for list_tasks");

            string? project = string.IsNullOrWhiteSpace(listArgs.Project) ? _defaultProject : listArgs.Project;
            var tasks = await _client.ListTasksAsync(project, listArgs.Status, listArgs.IncludeAbandoned);

            return new ToolResponse
            {
                Result = new
                {
                    tasks,
                    count = tasks.Count,
                    project = project
                }
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Failed to list tasks: {ex.Message}" };
        }
    }
}
