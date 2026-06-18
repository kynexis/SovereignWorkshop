using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class RedoCommandHandler : ICommandHandler
{
    private readonly IArtificerHandler _artificerHandler;
    private readonly ILogger<RedoCommandHandler> _logger;

    public string Name => "/redo";
    public string Description => "Re-apply the last rolled-back milestone's changes.";

    public RedoCommandHandler(
        IArtificerHandler artificerHandler,
        ILogger<RedoCommandHandler> logger)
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

        var redoSessionId = context.SessionId;
        await _artificerHandler.RedoMilestoneAsync(blueprint.BlueprintId, redoSessionId, ct).ConfigureAwait(false);

        return new CommandResult(true, null, "Milestone changes re-applied successfully.", null);
    }
}
