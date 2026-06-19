using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class ClearCommandHandler : ICommandHandler
{
    public string Name => "/clear";
    public string Description => "Clear the terminal screen.";

    public ClearCommandHandler(
        ILogger<ClearCommandHandler> logger)
    {
        _logger = logger;
    }

    private readonly ILogger<ClearCommandHandler> _logger;

    public Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        return Task.FromResult<CommandResult?>(new CommandResult(
            true,
            null,
            "\u001b[2J\u001b[H",
            null));
    }
}
