namespace SovereignWorkshop.Librarian.Chroma
{
    public interface IChromaClient
    {
        Task<List<ChromaClient.ChromaCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default);
        Task<ChromaClient.ChromaCollection?> GetOrCreateCollectionAsync(string collectionName, CancellationToken cancellationToken = default);
        Task UpsertEmbeddingsAsync(string collectionId, string[] ids, IReadOnlyList<float[]> embeddings, IReadOnlyList<Dictionary<string, object>> metadatas, CancellationToken cancellationToken = default);
        Task<ChromaClient.ChromaQueryResult> GetRecordsAsync(string collectionId, string[] ids, object? where = null, int? limit = null, CancellationToken cancellationToken = default);
        // add additional signatures if you call them directly in tests/controllers
    }
}