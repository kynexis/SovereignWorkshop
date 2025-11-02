using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Responses;

using Microsoft.SemanticKernel;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Responses;

namespace SovereignWorkshopServer.Interfaces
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

        Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default);
    }
}
