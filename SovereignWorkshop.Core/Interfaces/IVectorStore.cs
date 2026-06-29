using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.RAG;

namespace SovereignWorkshop.Core.Interfaces
{
    public interface IVectorStore
    {
        // Upsert embeddings for all chunks belonging to a revelation into the vector DB.
        Task UpsertEmbeddingsForRevelationAsync(Guid revelationItemId, string collectionName, CancellationToken ct = default);

        // General-purpose upsert for a collection.
        Task UpsertVectorsAsync(string collectionName, IEnumerable<VectorRecord> vectors, CancellationToken ct = default);
    }
}