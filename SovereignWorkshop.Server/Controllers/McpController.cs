using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.MCP;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("mcp")]
public class McpController : ControllerBase
{
    private readonly IToolRegistryService _toolRegistry;
    private readonly ILogger<McpController> _logger;

    public McpController(IToolRegistryService toolRegistry, ILogger<McpController> logger)
    {
        _toolRegistry = toolRegistry;
        _logger = logger;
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
            ["builtin_terminal"] = "Terminal-only built-in tools (ask_question)",
            ["builtin_chat"] = "Chat-safe built-in agent tools (explore_codebase, update_todo)",
            ["web"] = "Web search and browsing",
            ["github"] = "GitHub API operations",
            ["task"] = "Kanban board task management (list, get, create, update)"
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
}
