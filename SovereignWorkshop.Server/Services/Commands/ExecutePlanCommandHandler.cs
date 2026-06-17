using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Hubs;

namespace SovereignWorkshop.Server.Services.Commands;

public class ExecutePlanCommandHandler : ICommandHandler
{
    private readonly IArtificerHandler _artificerHandler;
    private readonly IHubContext<ChatHub> _hub;
    private readonly ILogger<ExecutePlanCommandHandler> _logger;

    public string Name => "/execute-plan";
    public string Description => "Execute the active grounded blueprint via the Artificer.";

    public ExecutePlanCommandHandler(
        IArtificerHandler artificerHandler,
        IHubContext<ChatHub> hub,
        ILogger<ExecutePlanCommandHandler> logger)
    {
        _artificerHandler = artificerHandler;
        _hub = hub;
        _logger = logger;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var blueprint = context.Blueprint;
        if (blueprint == null)
        {
            return new CommandResult(false, "No active blueprint found. Use /commit-plan first.", null, null);
        }

        if (!blueprint.IsGrounded)
        {
            return new CommandResult(false, "Blueprint is not grounded. Wait for pre-flight grounding to complete.", null, null);
        }

        if (blueprint.RequiresHumanIntervention)
        {
            return new CommandResult(false, "Blueprint requires human intervention. Resolve blockers before executing.", null, null);
        }

        var execSummary = $"Executing blueprint: \"{blueprint.MasterObjective}\" -- {blueprint.Milestones.Count} milestone(s), {blueprint.Milestones.Sum(m => m.Steps.Count)} step(s).";

        var execSessionId = context.SessionId;
        var execBlueprintId = blueprint.BlueprintId;

        // Fire async execution in background
        _ = Task.Run(async () =>
        {
            try
            {
                var execResult = await _artificerHandler.ExecuteFullBlueprintAsync(execBlueprintId, execSessionId, ct).ConfigureAwait(false);

                if (execResult.Success)
                {
                    await _hub.Clients.Group(execSessionId).SendAsync("ExecutionComplete", new
                    {
                        blueprintId = execBlueprintId,
                        completedMilestones = execResult.CompletedMilestones,
                        totalMilestones = execResult.TotalMilestones
                    }).ConfigureAwait(false);
                }
                else
                {
                    await _hub.Clients.Group(execSessionId).SendAsync("ExecutionFailed", new
                    {
                        blueprintId = execBlueprintId,
                        error = execResult.Error,
                        completedMilestones = execResult.CompletedMilestones,
                        totalMilestones = execResult.TotalMilestones
                    }).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Blueprint execution failed for {BlueprintId}", execBlueprintId);
                await _hub.Clients.Group(execSessionId).SendAsync("ExecutionError", new
                {
                    blueprintId = execBlueprintId,
                    error = ex.Message
                }).ConfigureAwait(false);
            }
        }, ct);

        return new CommandResult(true, null, execSummary, null);
    }
}
