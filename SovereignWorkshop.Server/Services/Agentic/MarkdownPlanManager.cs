using System.Text.RegularExpressions;
using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Server.Services.Agentic;

/// <summary>
/// Manages TODO.md (plan) and execution_metadata.json (runtime state).
/// Provides read/write/update operations for both files.
/// </summary>
public class MarkdownPlanManager
{
    readonly ILogger<MarkdownPlanManager> _logger;
    readonly string _todoPath;
    readonly string _metadataPath;

    public MarkdownPlanManager(ILogger<MarkdownPlanManager> logger, string? workspaceRoot = null)
    {
        _logger = logger;
        var baseDir = workspaceRoot ?? Directory.GetCurrentDirectory();
        _todoPath = Path.Combine(baseDir, "TODO.md");
        _metadataPath = Path.Combine(baseDir, "execution_metadata.json");
    }

    public string TodoPath => _todoPath;
    public string MetadataPath => _metadataPath;

    // --- Plan (TODO.md) operations ---

    public async Task<List<StateMilestone>> ReadPlanAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_todoPath))
            return new List<StateMilestone>();

        var content = await File.ReadAllTextAsync(_todoPath, ct).ConfigureAwait(false);
        return MarkdownPlanParser.ParsePlan(content);
    }

    public async Task WritePlanAsync(List<StateMilestone> milestones, CancellationToken ct = default)
    {
        var sb = new StringBuilder();

        foreach (var milestone in milestones.OrderBy(m => m.Order))
        {
            sb.AppendLine($"## Milestone {milestone.Order}: {milestone.Description}");

            foreach (var step in milestone.Steps.OrderBy(s => s.StepOrder))
            {
                var checkbox = step.Status switch
                {
                    StepStatus.Completed => "[x]",
                    StepStatus.Active => "[/]",
                    StepStatus.Blocked => "[!]",
                    _ => "[ ]"
                };

                var line = $"- {checkbox} {step.Description}";

                if (step.TargetFilePaths.Count > 0)
                {
                    line += $" (targets: {string.Join(", ", step.TargetFilePaths)})";
                }

                if (!string.IsNullOrWhiteSpace(step.VerificationConstraint))
                {
                    line += $" [verification: {step.VerificationConstraint}]";
                }

                sb.AppendLine(line);
            }

            sb.AppendLine();
        }

        await File.WriteAllTextAsync(_todoPath, sb.ToString(), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates a single step's checkbox status in TODO.md using regex replacement.
    /// </summary>
    public async Task UpdateStepStatusAsync(int milestoneOrder, int stepOrder, StepStatus status, CancellationToken ct = default)
    {
        if (!File.Exists(_todoPath))
        {
            _logger.LogWarning("Cannot update step status: TODO.md does not exist.");
            return;
        }

        var content = await File.ReadAllTextAsync(_todoPath, ct).ConfigureAwait(false);
        var lines = content.Split('\n');

        bool inTargetMilestone = false;
        int stepCounter = 0;
        bool updated = false;

        var checkbox = status switch
        {
            StepStatus.Completed => "[x]",
            StepStatus.Active => "[/]",
            StepStatus.Blocked => "[!]",
            _ => "[ ]"
        };

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            // Check if we entered the target milestone
            if (!inTargetMilestone)
            {
                var milestoneMatch = Regex.Match(line, $"^##\\s*Milestone\\s*{milestoneOrder}[:\\s]");
                if (milestoneMatch.Success)
                {
                    inTargetMilestone = true;
                    stepCounter = 0;
                }
                continue;
            }

            // Check if we left the milestone (next milestone header)
            if (Regex.IsMatch(line, "^##\\s*Milestone\\s*\\d+[:\\s]"))
            {
                break;
            }

            // Check for task item
            var taskMatch = Regex.Match(line, @"^\s*-\s*\[([ xX/!])\]\s*(.*)$");
            if (taskMatch.Success)
            {
                stepCounter++;
                if (stepCounter == stepOrder)
                {
                    var newLine = Regex.Replace(line, @"\[[ xX/!]\]", checkbox);
                    lines[i] = newLine;
                    updated = true;
                    _logger.LogDebug("Updated step {Milestone}.{Step} to {Status} in TODO.md", milestoneOrder, stepOrder, status);
                    break;
                }
            }
        }

        if (!updated)
        {
            _logger.LogWarning("Could not find step {Milestone}.{Step} in TODO.md for status update to {Status}", milestoneOrder, stepOrder, status);
        }

        await File.WriteAllTextAsync(_todoPath, string.Join('\n', lines), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates milestone status in TODO.md by updating all its step checkboxes.
    /// </summary>
    public async Task UpdateMilestoneStatusAsync(int milestoneOrder, MilestoneStatus status, CancellationToken ct = default)
    {
        var stepStatus = status switch
        {
            MilestoneStatus.Completed => StepStatus.Completed,
            MilestoneStatus.Blocked => StepStatus.Blocked,
            MilestoneStatus.Pending => StepStatus.Pending,
            _ => StepStatus.Pending
        };

        if (!File.Exists(_todoPath))
            return;

        var content = await File.ReadAllTextAsync(_todoPath, ct).ConfigureAwait(false);
        var lines = content.Split('\n');

        bool inTargetMilestone = false;
        var taskRegex = new Regex(@"^\s*-\s*\[([ xX/!])\]\s*(.*)$");
        var checkbox = stepStatus switch
        {
            StepStatus.Completed => "[x]",
            StepStatus.Blocked => "[!]",
            StepStatus.Pending => "[ ]",
            _ => "[ ]"
        };

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            if (!inTargetMilestone)
            {
                var milestoneMatch = Regex.Match(line, $"^##\\s*Milestone\\s*{milestoneOrder}[:\\s]");
                if (milestoneMatch.Success)
                {
                    inTargetMilestone = true;
                }
                continue;
            }

            if (Regex.IsMatch(line, "^##\\s*Milestone\\s*\\d+[:\\s]"))
                break;

            if (taskRegex.IsMatch(line))
            {
                lines[i] = taskRegex.Replace(line, $"- {checkbox} ${2}");
            }
        }

        await File.WriteAllTextAsync(_todoPath, string.Join('\n', lines), ct).ConfigureAwait(false);
    }

    // --- Metadata (execution_metadata.json) operations ---

    public async Task<ExecutionMetadata?> ReadMetadataAsync(CancellationToken ct = default)
    {
        return await ExecutionMetadata.LoadAsync(_metadataPath).ConfigureAwait(false);
    }

    public async Task WriteMetadataAsync(ExecutionMetadata metadata, CancellationToken ct = default)
    {
        await metadata.SaveAsync(_metadataPath).ConfigureAwait(false);
    }

    // --- Composite operations ---

    /// <summary>
    /// Checks if a valid plan exists.
    /// </summary>
    public bool HasActivePlan()
    {
        return File.Exists(_todoPath) && File.Exists(_metadataPath);
    }

    /// <summary>
    /// Gets the active step from metadata.
    /// </summary>
    public (int MilestoneOrder, int StepOrder)? GetActiveStep(ExecutionMetadata? metadata)
    {
        if (metadata?.ActiveMilestoneOrder.HasValue == true && metadata.ActiveStepOrder.HasValue == true)
            return (metadata.ActiveMilestoneOrder.Value, metadata.ActiveStepOrder.Value);
        return null;
    }

    /// <summary>
    /// Sets the active step pointer in metadata.
    /// </summary>
    public void SetActiveStep(ExecutionMetadata metadata, int milestoneOrder, int stepOrder)
    {
        metadata.ActiveMilestoneOrder = milestoneOrder;
        metadata.ActiveStepOrder = stepOrder;
    }

    /// <summary>
    /// Cleans up plan files.
    /// </summary>
    public async Task CleanupAsync(CancellationToken ct = default)
    {
        try
        {
            if (File.Exists(_todoPath))
                File.Delete(_todoPath);
            if (File.Exists(_metadataPath))
                File.Delete(_metadataPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to cleanup plan files");
        }
        await Task.CompletedTask;
    }
}
