using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services.Agentic;

namespace SovereignWorkshop.Server.Services.Terminal;

public class CommandRouter : ICommandRouter
{
    private readonly Dictionary<string, ICommandHandler> _handlers;
    private readonly ISessionRepository _sessionRepo;
    private readonly MarkdownPlanManager _planManager;
    private readonly ILogger<CommandRouter> _logger;

    public CommandRouter(
        IEnumerable<ICommandHandler> handlers,
        ISessionRepository sessionRepo,
        MarkdownPlanManager planManager,
        ILogger<CommandRouter> logger)
    {
        _handlers = handlers.ToDictionary(h => h.Name.ToLowerInvariant(), h => h);
        _sessionRepo = sessionRepo;
        _planManager = planManager;
        _logger = logger;
    }

    public IReadOnlyList<string> GetCommandNames()
    {
        return _handlers.Keys.ToList().AsReadOnly();
    }

    public async Task<CommandResult?> TryExecuteAsync(string rawInput, CommandContext context, CancellationToken ct = default)
    {
        var trimmed = rawInput.TrimStart();
        if (!trimmed.StartsWith("/"))
        {
            return null;
        }

        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return null;
        }

        var commandName = parts[0].ToLowerInvariant();

        if (!_handlers.TryGetValue(commandName, out var handler))
        {
            return null;
        }

        _logger.LogDebug("CommandRouter: routing command '{Command}' for session {SessionId}", commandName, context.SessionId);

        // Build enriched context with blueprint and recent messages
        var enrichedContext = await BuildContextAsync(context, ct).ConfigureAwait(false);

        // Extract raw arguments (everything after the command name)
        if (parts.Length > 1)
        {
            enrichedContext.RawArguments = string.Join(" ", parts.Skip(1));
        }

        try
        {
            var result = await handler.ExecuteAsync(enrichedContext, ct).ConfigureAwait(false);

            if (result != null)
            {
                _logger.LogDebug("CommandRouter: '{Command}' returned Success={Success}", commandName, result.Success);
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CommandRouter: command '{Command}' threw an exception", commandName);
            return new CommandResult(false, $"Command execution error: {ex.Message}", null, null);
        }
    }

    async Task<CommandContext> BuildContextAsync(CommandContext baseContext, CancellationToken ct)
    {
        ActiveBlueprintState? blueprint = null;

        if (_planManager.HasActivePlan())
        {
            try
            {
                var metadata = await _planManager.ReadMetadataAsync(ct).ConfigureAwait(false);
                var milestones = await _planManager.ReadPlanAsync(ct).ConfigureAwait(false);

                if (metadata != null)
                {
                    blueprint = new ActiveBlueprintState
                    {
                        BlueprintId = metadata.BlueprintId,
                        MasterObjective = metadata.MasterObjective,
                        TargetProject = metadata.TargetProject,
                        FileScopes = milestones.SelectMany(m => m.Steps.SelectMany(s => s.TargetFilePaths)).Distinct().ToList(),
                        Milestones = milestones,
                        IsGrounded = metadata.IsGrounded,
                        EditEntropyCounter = metadata.EditEntropyCounter,
                        SameErrorRecursionCount = metadata.SameErrorRecursionCount,
                        LastCompilerErrorMessage = metadata.LastCompilerErrorMessage,
                        RequiresHumanIntervention = metadata.RequiresHumanIntervention,
                        DirtyFiles = metadata.DirtyFiles,
                        LastModifiedFilePath = metadata.LastModifiedFilePath,
                        IdentifiedBlockers = metadata.IdentifiedBlockers,
                        PreFlightFrictionNotes = new List<string>(),
                        ObserverSuggestedAdjustments = new List<string>()
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load plan state for command routing");
            }
        }

        // Load recent messages from session if not already provided
        IEnumerable<ServerMessage>? recentMessages = baseContext.RecentMessages;
        if (recentMessages == null && baseContext.SessionUuid.HasValue && baseContext.SessionUuid.Value != Guid.Empty)
        {
            try
            {
                var sessionDto = await _sessionRepo.GetByIdAsync(baseContext.SessionUuid.Value).ConfigureAwait(false);
                if (sessionDto?.SessionData?.Messages != null)
                {
                    recentMessages = sessionDto.SessionData.Messages
                        .Where(m => !string.Equals(m.SemanticRole, "system", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(m => m.CreatedUtc)
                        .Take(10)
                        .ToList();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load recent messages for session {SessionId}", baseContext.SessionUuid);
            }
        }

        return new CommandContext
        {
            SessionId = baseContext.SessionId,
            ConnectionId = baseContext.ConnectionId,
            SessionUuid = baseContext.SessionUuid,
            Blueprint = blueprint,
            RawArguments = baseContext.RawArguments,
            RecentMessages = recentMessages
        };
    }
}
