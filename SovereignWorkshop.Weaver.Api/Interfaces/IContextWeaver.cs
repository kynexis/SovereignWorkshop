using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Weaver.Api.Interfaces
{
    public interface IContextWeaver
    {
        /// <summary>
        /// Trigger the weave/archival flow in background (non-blocking). Implementations should queue work
        /// and return quickly. The host/container should supply necessary services via DI.
        /// </summary>
        Task TriggerWeaveInBackgroundAsync(
            IReadOnlyList<ServerMessage> currentConversation,
            string? conversationId,
            Func<List<ServerMessage>, string?, int?, Task>? onArchived = null, int? targetTokenBudget = null,
            CancellationToken cancellationToken = default);
    }
}