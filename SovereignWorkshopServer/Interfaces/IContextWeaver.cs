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
}
