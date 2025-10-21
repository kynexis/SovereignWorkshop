using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Services;

/// <summary>
/// Abstraction around your Gemini/Summarizer implementation.
/// Implement using your existing Gemini client (SovereignGeminiClient or WorkshopLibrary.Shared.Services.Gemini).
/// </summary>
public interface ISummarizer
{
    Task<int> CountTokensForMessagesAsync(IEnumerable<GhostChatMessageDto> messages, string? conversationId, CancellationToken cancellationToken = default);
    Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<GhostChatMessageDto> batch, string? conversationId, CancellationToken cancellationToken = default);
}