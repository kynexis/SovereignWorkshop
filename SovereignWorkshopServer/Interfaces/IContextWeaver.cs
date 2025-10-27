using SovereignWorkshopServer.Models; // Updated using statement

namespace SovereignWorkshopServer.Interfaces;

/// <summary>
/// Defines the public contract for the Royal Scribe, our lossless memory compression engine.
/// This service is responsible for monitoring conversation context size and performing
/// archiving and summarization duties to ensure long-term sustainability and memory fidelity.
/// </summary>
/// <summary>
/// Defines the public contract for the Royal Scribe (lossless memory compression).
/// </summary>
public interface IContextWeaver
{
    /// <summary>
    /// Trigger the context weaver as a background operation.
    /// onArchived receives archived message DTOs + summary + token count.
    /// </summary>
    public Task TriggerWeaveInBackgroundAsync(
        IReadOnlyList<GhostChatMessageDto> currentConversation,
        string? conversationId,
        Func<List<GhostChatMessageDto>, string?, int?, Task>? onArchived = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Intelligently processes raw context chunks, user query, and current conversation
    /// to generate a refined context string for injection into the LLM prompt.
    /// </summary>
    /// <param name="rawContextChunks">Raw context chunks retrieved from the vector database.</param>
    /// <param name="userQuery">The user's current query.</param>
    /// <param name="currentConversation">The current active conversation messages.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A processed and formatted context string.</returns>
    Task<string> ProcessAndInjectContextAsync(List<string> rawContextChunks, string userQuery, IReadOnlyList<GhostChatMessageDto> currentConversation, CancellationToken ct = default);
}
