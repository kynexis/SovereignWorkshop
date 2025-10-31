using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Responses;

namespace SovereignWorkshopServer.Interfaces
{
    public interface ILLMClient
    {
        Task<LLMResponse> GetResponseAsync(
            LLMRequest request,
            CancellationToken cancellationToken = default);

        Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default);
    }
}
