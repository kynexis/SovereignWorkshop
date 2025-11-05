using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;

namespace SovereignWorkshopServer.Interfaces;

/// <summary>
/// Defines the public contract for the Royal Scribe, our lossless memory compression engine.
/// This service is responsible for monitoring conversation context size and performing
/// archiving and summarization duties to ensure long-term sustainability and memory fidelity.
/// </summary>
public interface IContextWeaver
{
    /// <summary>
    /// Triggers the context weaver operation as a background task.
    /// Processes the given conversation and optionally invokes a callback function upon archival completion.
    /// </summary>
    /// <param name="currentConversation">The list of current conversation messages to be processed.</param>
    /// <param name="conversationId">The identifier of the conversation. Can be null if not provided.</param>
    /// <param name="onArchived">
    /// Optional callback function that is invoked when messages are archived.
    /// Provides the archived messages, a summary, and the token count as parameters.
    /// </param>
    /// <param name="cancellationToken">Token used to cancel the background operation if necessary.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public Task TriggerWeaveInBackgroundAsync(
        IReadOnlyList<ServerMessage> currentConversation,
        string? conversationId,
        Func<List<ServerMessage>, string?, int?, Task>? onArchived = null,
        CancellationToken cancellationToken = default);
}
