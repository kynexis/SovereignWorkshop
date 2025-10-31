using SovereignWorkshopServer.Models.Domain;

namespace SovereignWorkshopServer.Services;

/// <summary>
/// Abstraction around your Gemini/Summarizer implementation.
/// Implement using your existing Gemini client (SovereignGeminiClient or WorkshopLibrary.Shared.Services.Gemini).
/// </summary>
public interface ISummarizer
{
    Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default);
    Task<(string? summary, int? tokens)> SummarizeBatchAsync(IReadOnlyList<ServerMessage> batch, string? conversationId, CancellationToken cancellationToken = default);
}