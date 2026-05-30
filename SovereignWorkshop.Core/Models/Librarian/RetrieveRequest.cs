using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SovereignWorkshop.Core.Models.Librarian
{
    public class RetrieveRequest
    {
        public string Query { get; set; } = string.Empty;

        [Obsolete("Use CollectionNames instead to support multi-collection queries.")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CollectionName { get; set; }
        
        public List<string> CollectionNames { get; set; } = new();

        /// <summary>
        /// Number of chunks to retrieve from ChromaDB before reranking. Default 20.
        /// </summary>
        public int TopK { get; set; } = 20;

        /// <summary>
        /// Minimum relevance score threshold for ChromaDB results.
        /// </summary>
        public double? MinRelevanceScore { get; set; }

        /// <summary>
        /// Number of chunks to keep after reranking. Default 5.
        /// </summary>
        public int TopKReranked { get; set; } = 5;

        /// <summary>
        /// When true, the Librarian will rerank results and synthesize them using the 4B model
        /// before returning. Default true for the new pipeline.
        /// </summary>
        public bool Synthesize { get; set; } = true;
    }
}
