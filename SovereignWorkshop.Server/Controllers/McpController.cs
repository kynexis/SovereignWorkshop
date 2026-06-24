using Microsoft.AspNetCore.Mvc;
using Polly.CircuitBreaker;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Policies;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("mcp")]
public class McpController : ControllerBase
{
    private readonly IMcpService _mcpService;
    private readonly IToolRegistryService _toolRegistry;
    private readonly ILogger<McpController> _logger;
    private readonly ToolExecutionPolicyProvider _policyProvider;

    public McpController(IMcpService mcpService, IToolRegistryService toolRegistry, ILogger<McpController> logger, ToolExecutionPolicyProvider policyProvider)
    {
        _mcpService = mcpService;
        _toolRegistry = toolRegistry;
        _logger = logger;
        _policyProvider = policyProvider;
    }

    public record ToolCategoryInfo(string Category, string Description, string[] Tools);

    [HttpGet("categories")]
    public IActionResult GetCategories()
    {
        var categoryDescriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["search"] = "Search files by name, content, or directory structure",
            ["inspect"] = "Read file contents and analyze code structure (AST)",
            ["edit"] = "Create and modify files",
            ["build"] = "Run project builds and check compilation",
            ["builtin"] = "Built-in agent tools (ask_question, explore_codebase)",
            ["web"] = "Web search and browsing",
            ["github"] = "GitHub API operations"
        };

        var categories = _toolRegistry.GetCategories();
        var result = categories.Select(cat =>
        {
            var tools = _toolRegistry.GetToolDefinitionsForCategories(new[] { cat })
                .Select(t => t.Name).OrderBy(n => n).ToArray();
            var description = categoryDescriptions.TryGetValue(cat, out var desc) ? desc : $"Tools in the '{cat}' category";
            return new ToolCategoryInfo(cat, description, tools);
        }).OrderBy(c => c.Category);

        return Ok(result);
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