namespace SovereignWorkshop.Core.Interfaces
{
    public interface IVectorStore
    {
        // Upsert embeddings for all chunks belonging to a revelation into the vector DB.
        Task UpsertEmbeddingsForRevelationAsync(Guid revelationItemId, string collectionName, CancellationToken ct = default);
    }
}