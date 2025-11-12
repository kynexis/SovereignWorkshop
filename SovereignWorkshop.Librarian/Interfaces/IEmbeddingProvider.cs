namespace SovereignWorkshop.Librarian.Interfaces
{
    public enum EmbeddingType
    {
        Document,
        Query
    }

    public interface IEmbeddingProvider
    {
        Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default);
    }
}