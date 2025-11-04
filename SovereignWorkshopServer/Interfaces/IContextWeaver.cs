using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;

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
        IReadOnlyList<ServerMessage> currentConversation,
        string? conversationId,
        Func<List<ServerMessage>, string?, int?, Task>? onArchived = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Processes raw context chunks along with the user query and the current conversation
    /// to produce a refined and formatted context string for injection into the LLM prompt.
    /// </summary>
    /// <param name="rawContextChunks">A list of raw context chunks retrieved from the vector database.</param>
    /// <param name="userQuery">The user's query that serves as input to the process.</param>
    /// <param name="currentConversation">A read-only list of the current conversation messages.</param>
    /// <param name="modelSettings">Optional settings for LLM model configuration.</param>
    /// <param name="ct">A cancellation token to observe while waiting for the task to complete.</param>
    /// <returns>A task that represents the asynchronous operation, returning a processed context string.</returns>
    Task<string> ProcessAndInjectContextAsync(List<string> rawContextChunks, string userQuery,
        IReadOnlyList<ServerMessage> currentConversation, ModelSettings? modelSettings = null,
        CancellationToken ct = default);
}
