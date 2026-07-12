using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PromptsController : ControllerBase
{
    private readonly string _workspaceRoot;
    private readonly string _promptsDirectory;

    public PromptsController(IConfiguration config)
    {
        _workspaceRoot = config["WorkspaceRoot"] ?? Environment.CurrentDirectory;
        _promptsDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Prompts");
    }

    // Compose system prompt without persisting. Used for preview in the UI.
    // Request body: { "agentRole": "Observer", "customInstructions": "..." }
    [HttpPost("Compose")]
    public IActionResult Compose([FromBody] JsonElement body)
    {
        string agentRole = "Assistant";
        if (body.TryGetProperty("agentRole", out var roleProp))
        {
            var role = roleProp.GetString();
            if (!string.IsNullOrWhiteSpace(role))
                agentRole = role;
        }

        string? customInstructions = null;
        if (body.TryGetProperty("customInstructions", out var customProp) && customProp.ValueKind != JsonValueKind.Null)
        {
            customInstructions = customProp.GetString()?.Trim();
        }

        var composedPrompt = WorkspaceContextLoader.ComposeChatSystemPrompt(
            agentRole, customInstructions, _workspaceRoot, _promptsDirectory);

        return Ok(new { agentRole, customInstructions, systemInstructions = composedPrompt });
    }
}
