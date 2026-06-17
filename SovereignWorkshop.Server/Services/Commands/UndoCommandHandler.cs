using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class UndoCommandHandler : ICommandHandler
{
    private readonly IArtificerHandler _artificerHandler;
    private readonly ILogger<UndoCommandHandler> _logger;

    public string Name => "/undo";
    public string Description => "Roll back the current milestone's file changes.";

    public UndoCommandHandler(
        IArtificerHandler artificerHandler,
        ILogger<UndoCommandHandler> logger)
    {
        _artificerHandler = artificerHandler;
        _logger = logger;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var blueprint = context.Blueprint;
        if (blueprint == null)
        {
            return new CommandResult(false, "No active blueprint found.", null, null);
        }

        var undoSessionId = context.SessionId;
        await _artificerHandler.RollbackMilestoneAsync(blueprint.BlueprintId, undoSessionId, ct).ConfigureAwait(false);

        return new CommandResult(true, null, "Milestone rolled back successfully.", null);
    }
}
