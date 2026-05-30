using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshop.Core.Interfaces
{
    /// <summary>
    /// Result of a single chunk reranking operation.
    /// </summary>
    public sealed class RerankResult
    {
        /// <summary>
        /// Original index in the input chunks list.
        /// </summary>
        public int Index { get; set; }

        /// <summary>
        /// The chunk text.
        /// </summary>
        public string Text { get; set; } = string.Empty;

        /// <summary>
        /// Relevance score from the reranker (higher = more relevant).
        /// </summary>
        public double Score { get; set; }
    }

    /// <summary>
    /// Service for reranking retrieved text chunks against a query using a dedicated reranker model.
    /// </summary>
    public interface IRerankerService
    {
        /// <summary>
        /// Reranks a list of text chunks against a query and returns results sorted by relevance (descending).
        /// </summary>
        Task<List<RerankResult>> RerankAsync(
            string query,
            List<string> chunks,
            int? topK = null,
            CancellationToken cancellationToken = default);
    }
}