using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Server.Services;

// Decorator that serializes ILLMClient.GetResponseAsync calls per-slot via SlotQueueManager.
// When PromptSettings.SlotId is set, the request is enqueued through the corresponding slot queue,
// ensuring mutual exclusion (only one request per slot at a time).
public class SlotQueuedLLMClient : ILLMClient
{
    private readonly ILLMClient _inner;
    private readonly ISlotQueueManager _queueManager;
    private readonly ILogger<SlotQueuedLLMClient> _logger;

    public SlotQueuedLLMClient(ILLMClient inner, ISlotQueueManager queueManager, ILogger<SlotQueuedLLMClient> logger)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _queueManager = queueManager ?? throw new ArgumentNullException(nameof(queueManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyDictionary<string, string> Attributes => _inner.Attributes;

    public async Task<LLMResponse> GetResponseAsync(LLMRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));

        var slotId = request.ModelSettings?.Prompt?.SlotId;

        if (slotId.HasValue)
        {
            _logger.LogDebug("SlotQueuedLLMClient: queuing request for slot {SlotId}", slotId.Value);
            return await _queueManager.EnqueueWithResultAsync(
                slotId.Value,
                ct => _inner.GetResponseAsync(request, ct),
                SlotQueuePriority.Normal,
                cancellationToken).ConfigureAwait(false);
        }

        _logger.LogDebug("SlotQueuedLLMClient: no slot ID, bypassing queue");
        return await _inner.GetResponseAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public IAsyncEnumerable<string> StreamChatAsync(LLMRequest request, CancellationToken ct = default)
    {
        return _inner.StreamChatAsync(request, ct);
    }

    public Task<StreamingResponse> StreamWithToolExtractionAsync(LLMRequest request, Action<string> onToken, Action<string> onThinkingToken, CancellationToken ct = default)
    {
        return _inner.StreamWithToolExtractionAsync(request, onToken, onThinkingToken, ct);
    }

    public Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        return _inner.CountTokensForMessagesAsync(messages, conversationId, cancellationToken);
    }
}
