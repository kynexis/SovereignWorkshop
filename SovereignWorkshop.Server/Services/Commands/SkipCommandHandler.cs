using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services.Agentic;

namespace SovereignWorkshop.Server.Services.Commands;

public class SkipCommandHandler : ICommandHandler
{
    public string Name => "/skip";
    public string Description => "Skip the current active milestone or blocked step to allow execution to proceed.";

    private readonly ILogger<SkipCommandHandler> _logger;
    private readonly MarkdownPlanManager _planManager;

    public SkipCommandHandler(
        ILogger<SkipCommandHandler> logger,
        MarkdownPlanManager planManager)
    {
        _logger = logger;
        _planManager = planManager;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var blueprint = context.Blueprint;
        if (blueprint == null)
        {
            return new CommandResult(false, "No active blueprint found.", null, null);
        }

        // Find the current active milestone
        StateMilestone? activeMilestone = null;
        for (int i = 0; i < blueprint.Milestones.Count; i++)
        {
            if (blueprint.Milestones[i].Status == MilestoneStatus.Active)
            {
                activeMilestone = blueprint.Milestones[i];
                break;
            }
        }

        if (activeMilestone == null)
        {
            // Check if user specified a milestone by order number
            if (!string.IsNullOrEmpty(context.RawArguments))
            {
                if (int.TryParse(context.RawArguments.Trim(), out int requestedOrder))
                {
                    var targeted = blueprint.Milestones
                        .Where(m => m.Order == requestedOrder)
                        .FirstOrDefault();
                    if (targeted != null)
                    {
                        activeMilestone = targeted;
                    }
                }
            }
        }

        if (activeMilestone == null)
        {
            return new CommandResult(false, "No active milestone found to skip. Use /status to check blueprint state.", null, null);
        }

        // Mark the milestone as completed (skipped)
        activeMilestone.Status = MilestoneStatus.Completed;
        activeMilestone.ExecutionNotes = "[Skipped by operator]";

        // Also mark any active steps within the milestone as completed
        foreach (var step in activeMilestone.Steps)
        {
            if (step.Status == StepStatus.Active)
            {
                step.Status = StepStatus.Completed;
            }
        }

        // Clear blockers
        blueprint.IdentifiedBlockers.Clear();

        // Reset safety counters
        blueprint.EditEntropyCounter = 0;
        blueprint.SameErrorRecursionCount = 0;
        blueprint.LastCompilerErrorMessage = null;
        blueprint.RequiresHumanIntervention = false;

        // Persist
        await _planManager.WritePlanAsync(blueprint.Milestones, ct).ConfigureAwait(false);
        var metadata = await _planManager.ReadMetadataAsync(ct).ConfigureAwait(false);
        if (metadata != null)
        {
            metadata.EditEntropyCounter = 0;
            metadata.SameErrorRecursionCount = 0;
            metadata.LastCompilerErrorMessage = null;
            metadata.RequiresHumanIntervention = false;
            metadata.IdentifiedBlockers.Clear();
            await _planManager.WriteMetadataAsync(metadata, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Skipped milestone (order {Order}) for blueprint {BlueprintId}",
            activeMilestone.Order, blueprint.BlueprintId);

        return new CommandResult(
            true,
            null,
            $"Milestone {activeMilestone.Order} marked as skipped. Execution can proceed with /execute-plan.",
            null);
    }
}
