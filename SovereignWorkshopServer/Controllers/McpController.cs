using Microsoft.AspNetCore.Mvc;
using Polly.CircuitBreaker;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Policies;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("mcp")]
public class McpController : ControllerBase
{
    private readonly IMcpService _mcpService;
    private readonly ILogger<McpController> _logger;
    private readonly ToolExecutionPolicyProvider _policyProvider;

    public McpController(IMcpService mcpService, ILogger<McpController> logger, ToolExecutionPolicyProvider policyProvider)
    {
        _mcpService = mcpService;
        _logger = logger;
        _policyProvider = policyProvider;
    }

    [HttpGet("list_tools")]
    public async Task<IActionResult> ListTools()
    {
        try
        {
            var tools = await _mcpService.GetAvailableToolsAsync();
            return Ok(tools);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to list tools");
            return StatusCode(500, "Failed to list tools");
        }
    }

    public record ExecuteToolRequest(string ToolName, string Payload);

    [HttpPost("execute_tool")]
    public async Task<IActionResult> ExecuteTool([FromBody] ExecuteToolRequest req, CancellationToken ct)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.ToolName))
            return BadRequest("ToolName required");

        try
        {
            // Use the policy from the provider
            var result = await _policyProvider.ToolExecutionPolicy.ExecuteAsync(c => _mcpService.ExecuteToolAsync(req.ToolName, req.Payload, c), ct);
            return Ok(result);
        }
        catch (BrokenCircuitException<string>)
        {
            _logger.LogWarning("Tool execution request rejected due to open circuit for tool {ToolName}", req.ToolName);
            return StatusCode(503, "Tool execution temporarily unavailable (circuit open).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tool execution failed: {Tool}", req.ToolName);
            return StatusCode(500, "Tool execution failed");
        }
    }
}