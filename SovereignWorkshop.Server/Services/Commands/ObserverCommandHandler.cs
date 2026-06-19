using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class ObserverCommandHandler : ICommandHandler
{
    public string Name => "/observer";
    public string Description => "Chat with the Observer directly. Supports follow-ups with conversation history. Use /observer clear to reset.";

    private readonly IObserverHandler _observerHandler;
    private readonly ILogger<ObserverCommandHandler> _logger;
    private static readonly ConcurrentDictionary<string, List<string>> _conversationHistories = new();

    public ObserverCommandHandler(
        IObserverHandler observerHandler,
        ILogger<ObserverCommandHandler> logger)
    {
        _observerHandler = observerHandler;
        _logger = logger;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var instruction = context.RawArguments;
        if (string.IsNullOrWhiteSpace(instruction))
        {
            return new CommandResult(false, "Usage: /observer <instruction or question>", null, null);
        }

        var key = context.ConnectionId;

        // Handle /observer clear
        if (instruction.Trim().Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            _conversationHistories.TryRemove(key, out _);
            return new CommandResult(true, null, "Observer conversation history cleared.", null);
        }

        // Get or create conversation history for this connection
        var history = _conversationHistories.GetOrAdd(key, _ => new List<string>());

        _logger.LogInformation("Observer chat for {Conn}. History turns: {Count}", key, history.Count / 2);

        try
        {
            var result = await _observerHandler.ChatWithObserverAsync(instruction, history, ct).ConfigureAwait(false);

            // Append this exchange to history
            history.Add($"User: {instruction}");
            history.Add($"Observer: {result.Response}");

            var output = $"\x1b[33m[Observer]\x1b[0m\n{result.Response}";
            return new CommandResult(true, null, output, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Observer chat failed for {Conn}", key);
            return new CommandResult(false, $"Observer error: {ex.Message}", null, null);
        }
    }
}
