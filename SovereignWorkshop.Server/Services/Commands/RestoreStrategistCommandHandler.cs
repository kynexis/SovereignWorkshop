using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class RestoreStrategistCommandHandler : ICommandHandler
{
    private readonly ISlotStateManager _slotStateManager;
    private readonly ILogger<RestoreStrategistCommandHandler> _logger;

    public string Name => "/restore-strategist";
    public string Description => "Restore Strategist KV cache state from blueprint snapshot.";

    public RestoreStrategistCommandHandler(
        ISlotStateManager slotStateManager,
        ILogger<RestoreStrategistCommandHandler> logger)
    {
        _slotStateManager = slotStateManager;
        _logger = logger;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var blueprint = context.Blueprint;
        if (blueprint == null)
        {
            return new CommandResult(false, "No active blueprint found. Cannot restore Strategist state.", null, null);
        }

        var strategistSnapshot = $"strategist_{blueprint.BlueprintId}.bin";
        string? restoreSlotError = null;
        try
        {
            await _slotStateManager.LoadSlotStateAsync(0, strategistSnapshot, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to restore Strategist slot state for blueprint {BlueprintId}", blueprint.BlueprintId);
            restoreSlotError = ex.Message;
        }

        if (!string.IsNullOrEmpty(restoreSlotError))
        {
            return new CommandResult(false, restoreSlotError, null, null);
        }

        return new CommandResult(true, null, "Strategist session restored successfully.", null);
    }
}
