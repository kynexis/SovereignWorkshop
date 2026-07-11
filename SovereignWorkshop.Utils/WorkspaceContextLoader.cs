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
        string workspaceRoot,
        string rolePrompt,
        string agentsMd,
        string agenticInstructions)
    {
        var header = $"You have access to the workspace at: {workspaceRoot}\nWhen using tools, prefer absolute paths or paths relative to the workspace root.\n";

        var sb = new System.Text.StringBuilder();
        sb.Append(header);

        if (!string.IsNullOrEmpty(agentsMd))
        {
            sb.AppendLine("<workspace_context>");
            sb.AppendLine(agentsMd);
            sb.AppendLine("</workspace_context>");
            sb.AppendLine();
        }

        if (!string.IsNullOrEmpty(agenticInstructions))
        {
            sb.AppendLine("<agentic_instructions>");
            sb.AppendLine(agenticInstructions);
            sb.AppendLine("</agentic_instructions>");
            sb.AppendLine();
        }

        sb.Append(rolePrompt);
        return sb.ToString();
    }
}
