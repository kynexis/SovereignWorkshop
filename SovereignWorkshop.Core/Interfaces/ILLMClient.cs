using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.SemanticKernel;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Requests;
using SovereignWorkshop.Core.Models.Responses;

namespace SovereignWorkshop.Core.Interfaces
{
    public enum EmbeddingType
    {
        Document,
        Query
    }

    public interface ILLMClient
    {
        IReadOnlyDictionary<string, string> Attributes { get; }

        Task<LLMResponse> GetResponseAsync(
            LLMRequest request,
            CancellationToken cancellationToken = default);

        Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default);
    }
}
