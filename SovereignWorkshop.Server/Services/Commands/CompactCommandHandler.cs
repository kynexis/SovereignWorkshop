using System.Linq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Repositories;

namespace SovereignWorkshop.Server.Services.Commands;

public class CompactCommandHandler : ICommandHandler
{
    private readonly IContextCompactor _contextCompactor;
    private readonly ISessionRepository _sessionRepository;
    private readonly ILogger<CompactCommandHandler> _logger;

    public string Name => "/compact";
    public string Description => "Manually compact the entire session conversation into a summary.";

    public CompactCommandHandler(
        IContextCompactor contextCompactor,
        ISessionRepository sessionRepository,
        ILogger<CompactCommandHandler> logger)
    {
        _contextCompactor = contextCompactor;
        _sessionRepository = sessionRepository;
        _logger = logger;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        if (!context.SessionUuid.HasValue || context.SessionUuid.Value == Guid.Empty)
        {
            return new CommandResult(false, "No active session found. Start a session first.", null, null)
            {
                AssistantMessage = null
            };
        }

        var sessionUuid = context.SessionUuid.Value;
        var sessionDto = await _sessionRepository.GetByIdAsync(sessionUuid).ConfigureAwait(false);

        if (sessionDto == null)
        {
            return new CommandResult(false, "Session not found.", null, null)
            {
                AssistantMessage = null
            };
        }

        var messages = sessionDto.SessionData?.Messages;
        if (messages == null || messages.Count == 0)
        {
            return new CommandResult(false, "Session has no messages to compact.", null, null)
            {
                AssistantMessage = null
            };
        }

        // Map ServerMessages to LLMMessages for the compactor
        // Track index mapping so we can map compaction indices back to original message IDs
        var history = new List<LLMMessage>();
        var historyToMessageIndex = new List<int>();
        for (int i = 0; i < messages.Count; i++)
        {
            var content = messages[i].Contents?.FirstOrDefault()?.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(content)) continue;

            historyToMessageIndex.Add(i);
            history.Add(new LLMMessage
            {
                Role = messages[i].SemanticRole.ToLowerInvariant(),
                Content = content
            });
        }

        if (history.Count < 2)
        {
            return new CommandResult(false, "Not enough messages to compact.", null, null)
            {
                AssistantMessage = null
            };
        }

        _logger.LogInformation(
            "CompactCommandHandler: compacting {Count} messages for session {SessionId}",
            history.Count, sessionUuid);

        var compactionResult = await _contextCompactor.CompactAsync(history, 0, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(compactionResult.Summary) || compactionResult.RemovedIndices.Count == 0)
        {
            return new CommandResult(false, "Compaction produced no result.", null, null)
            {
                AssistantMessage = null
            };
        }

        // Map removed indices back to actual message IDs from the session
        var removedIds = new List<Guid>();
        foreach (var histIdx in compactionResult.RemovedIndices)
        {
            if (histIdx >= 0 && histIdx < historyToMessageIndex.Count)
            {
                var msgIdx = historyToMessageIndex[histIdx];
                removedIds.Add(messages[msgIdx].Id);
            }
        }

        // Mark original messages as compacted in the database
        if (removedIds.Count > 0)
        {
            await _sessionRepository.CompactMessagesAsync(sessionUuid, removedIds).ConfigureAwait(false);
        }

        var summaryText = $"[Context summary]\n{compactionResult.Summary}";
        var output = $"Context compacted: {compactionResult.RemovedIndices.Count} messages summarized ({compactionResult.Summary.Length} chars)";

        _logger.LogInformation(
            "CompactCommandHandler: compacted {Count} messages for session {SessionId} ({Chars} chars)",
            compactionResult.RemovedIndices.Count, sessionUuid, compactionResult.Summary.Length);

        return new CommandResult(true, null, output, null)
        {
            AssistantMessage = summaryText
        };
    }
}
