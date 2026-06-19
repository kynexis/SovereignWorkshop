using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class ObserverCommandHandler : ICommandHandler
{
    public string Name => "/observer";
    public string Description => "Query the Observer directly with an instruction or question (bypasses commit-plan flow).";

    public ObserverCommandHandler(
        IObserverHandler observerHandler,
        ILogger<ObserverCommandHandler> logger)
    {
        _observerHandler = observerHandler;
        _logger = logger;
    }

    private readonly IObserverHandler _observerHandler;
    private readonly ILogger<ObserverCommandHandler> _logger;

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var instruction = context.RawArguments;
        if (string.IsNullOrWhiteSpace(instruction))
        {
            return new CommandResult(false, "Usage: /observer <instruction or question>", null, null);
        }

        _logger.LogInformation("Observer direct query: '{Instruction}' for session {SessionId}", instruction, context.SessionId);

        try
        {
            var result = await _observerHandler.ExploreCodebaseAsync(instruction, ct).ConfigureAwait(false);

            var output = $"[Observer]\n{result.Findings}";
            return new CommandResult(true, null, output, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Observer direct query failed for session {SessionId}", context.SessionId);
            return new CommandResult(false, $"Observer error: {ex.Message}", null, null);
        }
    }
}
