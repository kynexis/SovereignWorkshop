using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services.Agentic;

namespace SovereignWorkshop.Server.Services.Commands;

public class ResumeExecutionCommandHandler : ICommandHandler
{
    private readonly ILogger<ResumeExecutionCommandHandler> _logger;
    private readonly MarkdownPlanManager _planManager;

    public string Name => "/resume-execution";
    public string Description => "Clear human intervention flags and safety counters to resume execution.";

    public ResumeExecutionCommandHandler(
        ILogger<ResumeExecutionCommandHandler> logger,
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

        if (!blueprint.RequiresHumanIntervention)
        {
            return new CommandResult(false, "Blueprint does not require human intervention. Use /execute-plan to run.", null, null);
        }

        // Clear intervention flag and reset safety counters
        blueprint.RequiresHumanIntervention = false;
        blueprint.EditEntropyCounter = 0;
        blueprint.SameErrorRecursionCount = 0;
        blueprint.LastCompilerErrorMessage = null;

        // Clear blockers
        blueprint.IdentifiedBlockers.Clear();

        // Persist
        await _planManager.WritePlanAsync(blueprint.Milestones, ct).ConfigureAwait(false);
        var metadata = await _planManager.ReadMetadataAsync(ct).ConfigureAwait(false);
        if (metadata != null)
        {
            metadata.RequiresHumanIntervention = false;
            metadata.EditEntropyCounter = 0;
            metadata.SameErrorRecursionCount = 0;
            metadata.LastCompilerErrorMessage = null;
            metadata.IdentifiedBlockers.Clear();
            await _planManager.WriteMetadataAsync(metadata, ct).ConfigureAwait(false);
        }

        return new CommandResult(
            true,
            null,
            "Intervention cleared. Safety counters reset. Use /execute-plan to resume.",
            null);
    }
}
