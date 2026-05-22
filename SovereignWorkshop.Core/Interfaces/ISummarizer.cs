using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Core.Interfaces;

/// <summary>
/// Abstraction around Gemini/Summarizer implementation.
/// </summary>
public interface ISummarizer
{
    Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default);
    Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<ServerMessage> batch, string? conversationId, bool skipSlotQueue = false, CancellationToken cancellationToken = default);
}