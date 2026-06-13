using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Server.Services;

public class FocusChainEngine
{
    readonly ILogger<FocusChainEngine> _logger;

    public FocusChainEngine(ILogger<FocusChainEngine> logger)
    {
        _logger = logger;
    }

    public string? BuildFocusChainXml(string? blueprintPath = null)
    {
        var path = blueprintPath ?? Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");

        if (!File.Exists(path))
            return null;

        ActiveBlueprintState? state;
        try
        {
            var json = File.ReadAllText(path);
            state = JsonSerializer.Deserialize<ActiveBlueprintState>(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read blueprint state from {Path}", path);
            return null;
        }

        if (state == null)
            return null;

        var activeMilestone = state.Milestones.FirstOrDefault(m => m.Status == MilestoneStatus.Active);
        if (activeMilestone == null)
            return null;

        var sb = new StringBuilder();
        sb.AppendLine("<focus_chain>");
        sb.AppendLine($"  <objective>{EscapeXml(state.MasterObjective)}</objective>");
        sb.AppendLine($"  <scope>{EscapeXml(state.TargetProject)}</scope>");
        sb.AppendLine($"  <milestone id=\"{activeMilestone.Order}\" status=\"{activeMilestone.Status.ToString().ToLowerInvariant()}\">");
        sb.AppendLine($"    <description>{EscapeXml(activeMilestone.Description)}</description>");

        if (!string.IsNullOrWhiteSpace(activeMilestone.ExecutionNotes))
        {
            sb.AppendLine($"    <notes>{EscapeXml(activeMilestone.ExecutionNotes)}</notes>");
        }

        sb.AppendLine("    <steps>");
        foreach (var step in activeMilestone.Steps)
        {
            var stepId = $"{activeMilestone.Order}.{step.StepOrder}";
            sb.AppendLine($"      <step id=\"{stepId}\" status=\"{step.Status.ToString().ToLowerInvariant()}\">");
            sb.AppendLine($"        <description>{EscapeXml(step.Description)}</description>");

            if (step.TargetFilePaths.Count > 0)
            {
                sb.AppendLine("        <files>");
                foreach (var fp in step.TargetFilePaths)
                {
                    sb.AppendLine($"          <file>{EscapeXml(fp)}</file>");
                }
                sb.AppendLine("        </files>");
            }

            if (!string.IsNullOrWhiteSpace(step.VerificationConstraint))
            {
                sb.AppendLine($"        <verification>{EscapeXml(step.VerificationConstraint)}</verification>");
            }

            sb.AppendLine("      </step>");
        }
        sb.AppendLine("    </steps>");
        sb.AppendLine("  </milestone>");

        // Blockers
        sb.Append("  <blockers>");
        if (state.IdentifiedBlockers.Count == 0)
        {
            sb.Append("None");
        }
        else
        {
            sb.AppendLine();
            foreach (var blocker in state.IdentifiedBlockers)
            {
                sb.AppendLine($"    <blocker code=\"{EscapeXml(blocker.Code)}\">{EscapeXml(blocker.Description)}</blocker>");
            }
        }
        sb.AppendLine("</blockers>");

        // Friction notes
        if (state.PreFlightFrictionNotes.Count > 0)
        {
            sb.AppendLine("  <friction_notes>");
            foreach (var note in state.PreFlightFrictionNotes)
            {
                sb.AppendLine($"    <note>{EscapeXml(note)}</note>");
            }
            sb.AppendLine("  </friction_notes>");
        }

        // Safety counters
        sb.AppendLine($"  <safety edit_entropy=\"{state.EditEntropyCounter}\" error_recursion=\"{state.SameErrorRecursionCount}\" requires_human=\"{state.RequiresHumanIntervention}\" />");

        sb.AppendLine("</focus_chain>");

        return sb.ToString();
    }

    static string EscapeXml(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;
        return value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;")
            .Replace("'", "&apos;");
    }
}
