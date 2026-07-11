using System.Diagnostics;

namespace SovereignWorkshop.Utils;

public static class WorkspaceContextLoader
{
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
