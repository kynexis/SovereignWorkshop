using SovereignWorkshopServer.Models;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;

namespace SovereignWorkshopServer.Interfaces
{
    public interface ILLMClient
    {
        Task<LLMResponse> GetResponseAsync(
            LLMRequest request,
            CancellationToken cancellationToken = default);

        Task<int> CountTokensForMessagesAsync(IEnumerable<GhostChatMessageDto> messages, string? conversationId, CancellationToken cancellationToken = default);
    }
}
