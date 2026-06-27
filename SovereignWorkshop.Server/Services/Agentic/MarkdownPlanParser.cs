using System.Text.RegularExpressions;
using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Server.Services.Agentic;

/// <summary>
/// Regex-based parser for GFM task-list markdown plans (TODO.md).
/// Extracts milestones, steps, target files, and verification constraints.
/// </summary>
public static class MarkdownPlanParser
{
    static readonly Regex MilestoneHeaderRegex = new(
        @"^##\s*Milestone\s*(\d+)[:\s]*(.*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    static readonly Regex TaskItemRegex = new(
        @"^\s*-\s*\[([ xX/!])\]\s*(.*)$",
        RegexOptions.Compiled);

    static readonly Regex TargetFilesRegex = new(
        @"\[?targets?:\s*([^)\]]+)\]?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    static readonly Regex VerificationRegex = new(
        @"\[verification:\s*([^\]]+)\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Parses a markdown plan into structured milestones and steps.
    /// </summary>
    public static List<StateMilestone> ParsePlan(string markdown)
    {
        var milestones = new List<StateMilestone>();
        StateMilestone? currentMilestone = null;
        int stepCounter = 0;

        foreach (var line in SplitLines(markdown))
        {
            var trimmed = line.Trim();

            // Skip empty lines, headers that aren't milestones, and non-task content
            if (string.IsNullOrEmpty(trimmed))
                continue;

            // Check for milestone header
            var headerMatch = MilestoneHeaderRegex.Match(trimmed);
            if (headerMatch.Success)
            {
                currentMilestone = new StateMilestone
                {
                    Order = int.Parse(headerMatch.Groups[1].Value),
                    Description = headerMatch.Groups[2].Value.Trim(),
                    Status = MilestoneStatus.Pending,
                    ExecutionNotes = string.Empty
                };
                milestones.Add(currentMilestone);
                stepCounter = 0;
                continue;
            }

            // Check for task list item
            if (currentMilestone != null)
            {
                var taskMatch = TaskItemRegex.Match(trimmed);
                if (taskMatch.Success)
                {
                    stepCounter++;
                    var statusChar = taskMatch.Groups[1].Value;
                    var rawDescription = taskMatch.Groups[2].Value.Trim();

                    var stepStatus = statusChar switch
                    {
                        "x" or "X" => StepStatus.Completed,
                        "/" => StepStatus.Active,
                        "!" => StepStatus.Blocked,
                        _ => StepStatus.Pending
                    };

                    // Extract targets
                    var targets = ExtractTargets(rawDescription);

                    // Extract verification
                    var verification = ExtractVerification(rawDescription);

                    // Clean description: remove targets and verification annotations for readability
                    var cleanDescription = rawDescription;
                    cleanDescription = TargetFilesRegex.Replace(cleanDescription, "").Trim();
                    cleanDescription = VerificationRegex.Replace(cleanDescription, "").Trim();
                    cleanDescription = cleanDescription.TrimEnd(',').Trim();

                    currentMilestone.Steps.Add(new TechnicalStep
                    {
                        StepOrder = stepCounter,
                        Description = cleanDescription,
                        Status = stepStatus,
                        TargetFilePaths = targets,
                        VerificationConstraint = verification
                    });
                }
            }
        }

        milestones.Sort((a, b) => a.Order.CompareTo(b.Order));
        foreach (var m in milestones)
        {
            m.Steps.Sort((a, b) => a.StepOrder.CompareTo(b.StepOrder));

            // Derive milestone status from step statuses
            if (m.Steps.Count == 0)
            {
                m.Status = MilestoneStatus.Pending;
            }
            else if (m.Steps.All(s => s.Status == StepStatus.Completed))
            {
                m.Status = MilestoneStatus.Completed;
            }
            else if (m.Steps.Any(s => s.Status == StepStatus.Active))
            {
                m.Status = MilestoneStatus.Active;
            }
            else if (m.Steps.Any(s => s.Status == StepStatus.Blocked))
            {
                m.Status = MilestoneStatus.Blocked;
            }
            else
            {
                m.Status = MilestoneStatus.Pending;
            }
        }

        return milestones;
    }

    static List<string> ExtractTargets(string description)
    {
        var targets = new List<string>();
        var match = TargetFilesRegex.Match(description);
        if (match.Success)
        {
            targets = match.Groups[1].Value
                .Split(',')
                .Select(t => t.Trim())
                .Where(t => !string.IsNullOrEmpty(t))
                .ToList();
        }
        return targets;
    }

    static string ExtractVerification(string description)
    {
        var match = VerificationRegex.Match(description);
        return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
    }

    static string[] SplitLines(string text)
    {
        return text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
    }
}
