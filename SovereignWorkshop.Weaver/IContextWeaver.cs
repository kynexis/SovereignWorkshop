using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshop.Weaver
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
            Func<List<ServerMessage>, string?, int?, Task>? onArchived = null,
            CancellationToken cancellationToken = default);
    }
}