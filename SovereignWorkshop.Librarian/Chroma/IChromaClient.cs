using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshop.Librarian.Chroma
{
    public interface IChromaClient
    {
        Task<List<ChromaClient.ChromaCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default);
        Task<ChromaClient.ChromaCollection?> GetOrCreateCollectionAsync(string collectionName, CancellationToken cancellationToken = default);
        Task UpsertEmbeddingsAsync(string collectionId, string[] ids, IReadOnlyList<float[]> embeddings, IReadOnlyList<Dictionary<string, object>> metadatas, CancellationToken cancellationToken = default);
        Task<ChromaClient.ChromaQueryResult> GetRecordsAsync(string collectionId, string[] ids, object? where = null, int? limit = null, CancellationToken cancellationToken = default);
        Task<ChromaClient.ChromaQueryResult> QueryEmbeddingsAsync(string collectionId, float[] queryEmbedding, int nResults, object? where = null, CancellationToken cancellationToken = default);
        Task DeleteCollectionAsync(string collectionId, CancellationToken cancellationToken = default);
    }
}