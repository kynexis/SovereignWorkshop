using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Hubs;

namespace SovereignWorkshop.Server.Services.Terminal.Commands;

public class ArchiveExecutionCommandHandler : ICommandHandler
{
    private readonly IExecutionArchiver? _executionArchiver;
    private readonly IHubContext<ChatHub> _hub;
    private readonly ILogger<ArchiveExecutionCommandHandler> _logger;

    public string Name => "/archive-execution";
    public string Description => "Archive execution results into the Librarian knowledge base.";

    public ArchiveExecutionCommandHandler(
        IHubContext<ChatHub> hub,
        ILogger<ArchiveExecutionCommandHandler> logger,
        IExecutionArchiver? executionArchiver = null)
    {
        _executionArchiver = executionArchiver;
        _hub = hub;
        _logger = logger;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        if (_executionArchiver == null)
        {
            return new CommandResult(false, "Archival is unavailable — RAG is disabled.", null, null);
        }

        var blueprint = context.Blueprint;
        if (blueprint == null)
        {
            return new CommandResult(false, "No active blueprint found. Use /commit-plan first.", null, null);
        }

        var archiveSessionId = context.SessionId;
        var archiveBlueprintId = blueprint.BlueprintId;

        // Fire async archival in background
        _ = Task.Run(async () =>
        {
            try
            {
                await _hub.Clients.Group(archiveSessionId).SendAsync("ArchivingStarted", new
                {
                    blueprintId = archiveBlueprintId,
                    bookTitle = blueprint.MasterObjective
                }).ConfigureAwait(false);

                var archivalResult = await _executionArchiver.ArchiveExecutionAsync(blueprint, ct).ConfigureAwait(false);

                await _hub.Clients.Group(archiveSessionId).SendAsync(
                    archivalResult.Success ? "ArchivingComplete" : "ArchivingFailed", new
                    {
                        blueprintId = archiveBlueprintId,
                        success = archivalResult.Success,
                        bookTitle = archivalResult.BookTitle,
                        sectionsArchived = archivalResult.SectionsArchived,
                        error = archivalResult.Error
                    }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Archive execution failed for {BlueprintId}", archiveBlueprintId);
                await _hub.Clients.Group(archiveSessionId).SendAsync("ArchivingFailed", new
                {
                    blueprintId = archiveBlueprintId,
                    error = ex.Message
                }).ConfigureAwait(false);
            }
        }, ct);

        await Task.CompletedTask;
        return new CommandResult(
            true,
            null,
            "Archiving started in background. Check SignalR events for progress.",
            null);
    }
}
