using SovereignMCPServer.Clients;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Tools.Kanban;

public class CreateTask : IMcpTool
{
    private readonly SovereignServerClient _client;
    private readonly string _defaultProject;

    public CreateTask(SovereignServerClient client, string defaultProject)
    {
        _client = client;
        _defaultProject = defaultProject;
    }

    public string Name => "create_task";

    public string Description =>
        "Create a new kanban board task. Title is required. If no project is specified, defaults to the configured project name. Status defaults to 'backlog' and priority to 'medium' on the server side.";

    public string Category => "task";

    public Type ArgType => typeof(CreateTaskArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        try
        {
            var createArgs = args as CreateTaskArgs
                ?? throw new InvalidOperationException("Invalid args type for create_task");

            if (string.IsNullOrWhiteSpace(createArgs.Title))
                return new ToolResponse { Error = "Task title is required" };

            string? project = string.IsNullOrWhiteSpace(createArgs.Project) ? _defaultProject : createArgs.Project;

            var task = await _client.CreateTaskAsync(
                createArgs.Title.Trim(),
                project,
                createArgs.Description,
                createArgs.Status,
                createArgs.Priority,
                createArgs.Labels,
                createArgs.Assignee);

            return new ToolResponse { Result = task };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Failed to create task: {ex.Message}" };
        }
    }
}
