using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AgentController : ControllerBase
{
    readonly AgenticExecutor _executor;
    readonly ILogger<AgentController> _logger;

    public AgentController(AgenticExecutor executor, ILogger<AgentController> logger)
    {
        _executor = executor;
        _logger = logger;
    }

    public record ExploreRequest(
        string Prompt,
        string? SystemInstruction,
        int SlotId = 1,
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
            var result = await _executor.ExecuteAsync(
                req.Prompt,
                req.SystemInstruction,
                req.SlotId,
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
}
