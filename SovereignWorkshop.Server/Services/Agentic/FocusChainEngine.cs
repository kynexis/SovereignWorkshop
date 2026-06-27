using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Server.Services.Agentic;

/// <summary>
/// Generates XML focus chain for LLM context injection.
/// Uses Zoom-In/Zoom-Out pattern: collapsed roadmap + expanded active milestone.
/// </summary>
public class FocusChainEngine
{
    readonly ILogger<FocusChainEngine> _logger;
    readonly MarkdownPlanManager _planManager;

    public FocusChainEngine(ILogger<FocusChainEngine> logger, MarkdownPlanManager planManager)
    {
        _logger = logger;
        _planManager = planManager;
    }

    /// <summary>
    /// Builds the focus chain XML from TODO.md + execution_metadata.json.
    /// Returns null if no active plan exists.
    /// </summary>
    public async Task<string?> BuildFocusChainXmlAsync(CancellationToken ct = default)
    {
        if (!_planManager.HasActivePlan())
            return null;

        var milestones = await _planManager.ReadPlanAsync(ct).ConfigureAwait(false);
        var metadata = await _planManager.ReadMetadataAsync(ct).ConfigureAwait(false);

        if (milestones.Count == 0)
            return null;

        var activeMilestone = milestones.FirstOrDefault(m => m.Status == MilestoneStatus.Active);
        if (activeMilestone == null)
            return null;

        var sb = new StringBuilder();
        sb.AppendLine("<focus_chain>");
        sb.AppendLine($"  <objective>{EscapeXml(metadata?.MasterObjective ?? string.Empty)}</objective>");
        if (!string.IsNullOrWhiteSpace(metadata?.TargetProject))
        {
            sb.AppendLine($"  <scope>{EscapeXml(metadata.TargetProject)}</scope>");
        }

        // Roadmap (zoomed out - all milestones collapsed)
        sb.AppendLine("  <roadmap>");
        foreach (var m in milestones.OrderBy(ms => ms.Order))
        {
            var statusStr = m.Status.ToString().ToLowerInvariant();
            sb.AppendLine($"    <milestone order=\"{m.Order}\" status=\"{statusStr}\">{EscapeXml(m.Description)}</milestone>");
        }
        sb.AppendLine("  </roadmap>");

        // Active milestone (zoomed in - full detail)
        sb.AppendLine($"  <active_milestone order=\"{activeMilestone.Order}\">");
        sb.AppendLine($"    <description>{EscapeXml(activeMilestone.Description)}</description>");

        if (!string.IsNullOrWhiteSpace(activeMilestone.ExecutionNotes))
        {
            sb.AppendLine($"    <notes>{EscapeXml(activeMilestone.ExecutionNotes)}</notes>");
        }

        sb.AppendLine("    <steps>");
        foreach (var step in activeMilestone.Steps.OrderBy(s => s.StepOrder))
        {
            var stepId = $"{activeMilestone.Order}.{step.StepOrder}";
            var statusStr = step.Status.ToString().ToLowerInvariant();
            sb.AppendLine($"      <step id=\"{stepId}\" status=\"{statusStr}\">");
            sb.AppendLine($"        <description>{EscapeXml(step.Description)}</description>");

            if (step.TargetFilePaths.Count > 0)
            {
                sb.AppendLine("        <targets>");
                foreach (var fp in step.TargetFilePaths)
                {
                    sb.AppendLine($"          <file>{EscapeXml(fp)}</file>");
                }
                sb.AppendLine("        </targets>");
            }

            if (!string.IsNullOrWhiteSpace(step.VerificationConstraint))
            {
                sb.AppendLine($"        <verification>{EscapeXml(step.VerificationConstraint)}</verification>");
            }

            sb.AppendLine("      </step>");
        }
        sb.AppendLine("    </steps>");
        sb.AppendLine("  </active_milestone>");

        // Upcoming milestones (horizon awareness - next 2, description only)
        var upcoming = milestones.OrderBy(ms => ms.Order)
            .Where(ms => ms.Order > activeMilestone.Order && ms.Status != MilestoneStatus.Completed)
            .Take(2)
            .ToList();

        if (upcoming.Any())
        {
            sb.AppendLine("  <upcoming>");
            foreach (var m in upcoming)
            {
                sb.AppendLine($"    <milestone order=\"{m.Order}\">{EscapeXml(m.Description)}</milestone>");
            }
            sb.AppendLine("  </upcoming>");
        }

        // Blockers
        if (metadata?.IdentifiedBlockers != null && metadata.IdentifiedBlockers.Count > 0)
        {
            sb.AppendLine("  <blockers>");
            foreach (var blocker in metadata.IdentifiedBlockers)
            {
                sb.AppendLine($"    <blocker code=\"{EscapeXml(blocker.Code)}\">{EscapeXml(blocker.Description)}</blocker>");
            }
            sb.AppendLine("  </blockers>");
        }

        // Safety counters
        var entropy = metadata?.EditEntropyCounter ?? 0;
        var recursion = metadata?.SameErrorRecursionCount ?? 0;
        var needsHuman = metadata?.RequiresHumanIntervention ?? false;
        sb.AppendLine($"  <safety edit_entropy=\"{entropy}\" error_recursion=\"{recursion}\" requires_human=\"{needsHuman}\" />");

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
