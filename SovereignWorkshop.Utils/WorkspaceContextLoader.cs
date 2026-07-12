using System.Diagnostics;

namespace SovereignWorkshop.Utils;

public static class WorkspaceContextLoader
{
    static readonly Dictionary<string, string> AgentPromptFiles = new()
    {
        { "Strategist", "Strategist.md" },
        { "Observer", "ObserverPlan.md" },
        { "Artificer", "ArtificerBuild.md" },
        { "CodeReviewer", "CodeReview.md" },
        { "SecurityAuditor", "SecurityAudit.md" }
    };

    static readonly HashSet<string> RolesWithFullContext = new(StringComparer.OrdinalIgnoreCase)
    {
        "Observer", "Artificer", "CodeReviewer", "SecurityAuditor"
    };

    public static string LoadAgentsMd(string workspaceRoot)
    {
        try
        {
            var path = Path.Combine(workspaceRoot, "AGENTS.md");
            if (File.Exists(path))
                return File.ReadAllText(path).Trim();
        }
        catch
        {
            // Non-fatal: workspace context is optional
        }
        return string.Empty;
    }

    public static string LoadAgenticInstructions(string workspaceRoot)
    {
        try
        {
            var path = Path.Combine(workspaceRoot, "AgenticInstructions.md");
            if (File.Exists(path))
                return File.ReadAllText(path).Trim();
        }
        catch
        {
            // Non-fatal: agentic instructions are optional
        }
        return string.Empty;
    }

    public static string? LoadAgentPrompt(string agentRole, string promptsDirectory)
    {
        if (!AgentPromptFiles.TryGetValue(agentRole, out var fileName))
            return null;

        try
        {
            var path = Path.Combine(promptsDirectory, fileName);
            if (File.Exists(path))
                return File.ReadAllText(path).Trim();
        }
        catch
        {
            // Non-fatal: agent prompt is optional
        }
        return null;
    }

    public static string ComposeChatSystemPrompt(
        string agentRole,
        string? customInstructions,
        string workspaceRoot,
        string promptsDirectory)
    {
        var sb = new System.Text.StringBuilder();

        // 1. Agent-specific role prompt
        var rolePrompt = LoadAgentPrompt(agentRole, promptsDirectory);
        if (!string.IsNullOrEmpty(rolePrompt))
        {
            sb.AppendLine(rolePrompt);
        }

        // 2. User custom instructions
        if (!string.IsNullOrWhiteSpace(customInstructions))
        {
            sb.AppendLine(customInstructions.Trim());
        }

        // 3. Workspace context + AgenticInstructions (only for roles that need full context)
        if (RolesWithFullContext.Contains(agentRole))
        {
            var agentsMd = LoadAgentsMd(workspaceRoot);
            if (!string.IsNullOrEmpty(agentsMd))
            {
                sb.AppendLine("<workspace_context>");
                sb.AppendLine(agentsMd);
                sb.AppendLine("</workspace_context>");
            }

            var agenticInstructions = LoadAgenticInstructions(workspaceRoot);
            if (!string.IsNullOrEmpty(agenticInstructions))
            {
                sb.AppendLine("<agentic_instructions>");
                sb.AppendLine(agenticInstructions);
                sb.AppendLine("</agentic_instructions>");
            }
        }

        return sb.ToString().Trim();
    }

    public static string ComposeSystemPrompt(
        string rolePrompt,
        string workspaceRoot,
        string agentsMd,
        string toolsXml,
        string agenticInstructions)
    {
        var sb = new System.Text.StringBuilder();

        // 1. Role-specific prompt
        if (!string.IsNullOrEmpty(rolePrompt))
        {
            sb.AppendLine(rolePrompt.Trim());
        }

        // 2. Workspace context
        sb.AppendLine($"You have access to the workspace at: {workspaceRoot}");
        sb.AppendLine("When using tools, prefer absolute paths or paths relative to the workspace root.");

        if (!string.IsNullOrEmpty(agentsMd))
        {
            sb.AppendLine("<workspace_context>");
            sb.AppendLine(agentsMd);
            sb.AppendLine("</workspace_context>");
        }

        // 3. Tool schemas
        if (!string.IsNullOrEmpty(toolsXml))
        {
            sb.AppendLine(toolsXml.Trim());
        }

        // 4. Agentic instructions
        if (!string.IsNullOrEmpty(agenticInstructions))
        {
            sb.AppendLine("<agentic_instructions>");
            sb.AppendLine(agenticInstructions);
            sb.AppendLine("</agentic_instructions>");
        }

        return sb.ToString().Trim();
    }
}
