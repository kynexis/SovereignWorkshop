using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.Agentic;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AgentController : ControllerBase
{
    readonly AgenticExecutor _executor;
    readonly ILogger<AgentController> _logger;
    readonly string _workspaceRoot;

    public AgentController(
        AgenticExecutor executor,
        ILogger<AgentController> logger,
        IConfiguration config)
    {
        _executor = executor;
        _logger = logger;
        _workspaceRoot = config["WorkspaceRoot"] ?? Environment.CurrentDirectory;
    }

    public record ExploreRequest(
        string Prompt,
        string? SystemInstruction,
        int SlotId = 0,
        string[]? EnabledCategories = null,
        string[]? ToolNames = null,
        int MaxIterations = 10);

    [HttpPost("explore")]
    public async Task<IActionResult> Explore(
        [FromBody] ExploreRequest req,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Prompt))
            return BadRequest("Prompt is required.");

        _logger.LogInformation(
            "Agent explore request: slot={SlotId}, tools={Tools}, maxIter={Max}",
            req.SlotId,
            req.ToolNames?.Length ?? 0,
            req.MaxIterations);

        try
        {
            var systemInstruction = BuildSystemInstruction(req.SystemInstruction);

            var result = await _executor.ExecuteAsync(
                req.Prompt,
                systemInstruction,
                req.SlotId,
                req.EnabledCategories,
                req.ToolNames,
                req.MaxIterations,
                ct);

            return Ok(new
            {
                content = result.Content,
                iterations = result.Iterations,
                toolResults = result.ToolResults,
                hitMaxIterations = result.HitMaxIterations
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Agent explore failed");
            return StatusCode(500, new { error = "Agent execution failed", detail = ex.Message });
        }
    }

    string BuildSystemInstruction(string? userInstruction)
    {
        var parts = new List<string>();

        parts.Add($"You are an autonomous code agent. Your workspace root is {_workspaceRoot}. Always use absolute paths within this workspace when using file system tools.");

        if (!string.IsNullOrWhiteSpace(userInstruction))
            parts.Add(userInstruction.Trim());

        return string.Join("\n\n", parts);
    }
}
