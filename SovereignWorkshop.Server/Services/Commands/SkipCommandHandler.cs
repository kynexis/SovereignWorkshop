using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class SkipCommandHandler : ICommandHandler
{
    public string Name => "/skip";
    public string Description => "Skip the current active milestone or blocked step to allow execution to proceed.";

    public SkipCommandHandler(
        ILogger<SkipCommandHandler> logger)
    {
        _logger = logger;
    }

    private readonly ILogger<SkipCommandHandler> _logger;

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
        var statePath = Path.Combine(Directory.GetCurrentDirectory(), "active_blueprint_state.json");
        var json = System.Text.Json.JsonSerializer.Serialize(blueprint,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(statePath, json, ct).ConfigureAwait(false);

        _logger.LogInformation("Skipped milestone (order {Order}) for blueprint {BlueprintId}",
            activeMilestone.Order, blueprint.BlueprintId);

        return new CommandResult(
            true,
            null,
            $"Milestone {activeMilestone.Order} marked as skipped. Execution can proceed with /execute-plan.",
            null);
    }
}
