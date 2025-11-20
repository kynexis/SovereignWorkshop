namespace SovereignWorkshop.Core.Interfaces
{
    

    public interface IEmbeddingProvider
    {
        Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default);
    }
}