using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshopServer.Interfaces
{
    // Provider-agnostic interface for producing embeddings. Concrete LLM adapters can implement this.
    public interface IEmbeddingProvider
    {
        Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default);
    }
}