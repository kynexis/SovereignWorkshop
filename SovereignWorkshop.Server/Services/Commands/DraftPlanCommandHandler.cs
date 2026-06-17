using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class DraftPlanCommandHandler : ICommandHandler
{
    private readonly ICommitPlanHandler _commitPlanHandler;
    private readonly ILogger<DraftPlanCommandHandler> _logger;

    public string Name => "/draft-plan";
    public string Description => "Generate a draft architectural plan from recent conversation history.";

    public DraftPlanCommandHandler(
        ICommitPlanHandler commitPlanHandler,
        ILogger<DraftPlanCommandHandler> logger)
    {
        _commitPlanHandler = commitPlanHandler;
        _logger = logger;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var recentMessages = context.RecentMessages
            ?.Where(m => !string.Equals(m.SemanticRole, "system", StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.CreatedUtc)
            .Take(10)
            .ToList();

        var draftResult = await _commitPlanHandler.DraftPlanAsync(recentMessages, ct).ConfigureAwait(false);

        if (!draftResult.success)
        {
            return new CommandResult(false, draftResult.error, null, null);
        }

        return new CommandResult(
            true,
            null,
            "Draft plan saved to active_plan_draft.md. Review and edit as needed.",
            null);
    }
}
