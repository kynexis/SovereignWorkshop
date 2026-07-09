using SovereignMCPServer.Clients;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Tools.Kanban;

public class GetTask : IMcpTool
{
    private readonly SovereignServerClient _client;

    public GetTask(SovereignServerClient client)
    {
        _client = client;
    }

    public string Name => "get_task";

    public string Description =>
        "Get a single task by its ID. Returns full task details including status, priority, labels, and assignee.";

    public string Category => "task";

    public Type ArgType => typeof(GetTaskArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        try
        {
            var getArgs = args as GetTaskArgs
                ?? throw new InvalidOperationException("Invalid args type for get_task");

            if (string.IsNullOrWhiteSpace(getArgs.Id))
                return new ToolResponse { Error = "Task ID is required" };

            var task = await _client.GetTaskAsync(getArgs.Id.Trim());
            return new ToolResponse { Result = task };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Failed to get task: {ex.Message}" };
        }
    }
}
