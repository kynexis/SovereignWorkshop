using SovereignMCPServer.Clients;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Tools.Kanban;

public class CreateTask : IMcpTool
{
    private readonly SovereignServerClient _client;

    public CreateTask(SovereignServerClient client)
    {
        _client = client;
    }

    public string Name => "create_task";

    public string Description =>
        "Create a new kanban board task. Title is required. Project is optional. Status defaults to 'backlog' and priority to 'medium' on the server side. Labels should be an array of strings.";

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

            var task = await _client.CreateTaskAsync(
                createArgs.Title.Trim(),
                NullIfEmpty(createArgs.Project),
                NullIfEmpty(createArgs.Description),
                NullIfEmpty(createArgs.Status),
                NullIfEmpty(createArgs.Priority),
                createArgs.Labels,
                NullIfEmpty(createArgs.Assignee));

            return new ToolResponse { Result = task };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Failed to create task: {ex.Message}" };
        }
    }

    static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
