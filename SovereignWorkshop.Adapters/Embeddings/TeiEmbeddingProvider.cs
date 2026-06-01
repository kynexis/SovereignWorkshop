using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Adapters.Embeddings
{
    public class TeiEmbeddingProvider : IEmbeddingProvider
    {
        private readonly HttpClient _http;
        private readonly ILogger<TeiEmbeddingProvider> _logger;

        // TEI doesn't strictly require the model name in the payload if only one model is loaded, 
        // but it's good practice to keep it for consistency with OpenAI API.
        
        public TeiEmbeddingProvider(IHttpClientFactory httpFactory, ILogger<TeiEmbeddingProvider> logger)
        {
            // Change this client name in Program.cs to point to TEI port (e.g., 8081 or whatever you choose)
            _http = httpFactory.CreateClient("TEI.Embedding"); 
            _logger = logger;
        }

        public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default)
        {
            var input = texts.ToArray();
            if (input.Length == 0) return Array.Empty<ReadOnlyMemory<float>>();

            try
            {
                // TEI Payload: model can be omitted if single model, but we'll pass it for safety.
                // Note: TEI often uses the "model_id" from its startup config. 
                var payload = new 
                { 
                    input = input,
                    truncate = true, // Good practice for embeddings to avoid OOM on very long chunks
                    normalize = true // Often useful for cosine similarity in ChromaDB
                };

                _logger.LogDebug("TeiEmbeddingProvider: requesting embeddings count={Count}", input.Length);

                var resp = await _http.PostAsJsonAsync("/v1/embeddings", payload, cancellationToken).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                // TEI Response is strictly OpenAI compatible: { "data": [ { "embedding": [...] } ] }
                var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                _logger.LogDebug("TeiEmbeddingProvider: raw response (first 500 chars): '{Json}'", 
                    json.Length > 500 ? json.Substring(0, 500) : json);

                // Simple deserialization since the format is guaranteed by TEI
                var response = JsonSerializer.Deserialize<TeiEmbeddingResponse>(json);

                if (response == null || response.Data == null)
                {
                    throw new InvalidOperationException("Failed to parse TEI embedding response.");
                }

                _logger.LogDebug("TeiEmbeddingProvider: deserialized {Count} data items, first embedding length={Len}",
                    response.Data.Count,
                    response.Data.Count > 0 ? response.Data[0].Embedding?.Length ?? 0 : -1);

                return response.Data.Select(d => new ReadOnlyMemory<float>(d.Embedding)).ToList();
            }
            catch (Exception ex) when (ex is not InvalidOperationException) // Let IsOpe exception through, wrap others.
            {
                _logger.LogError(ex, "TeiEmbeddingProvider: failed to generate embeddings");
                throw;
            }
        }

        // Internal DTOs for TEI response parsing
        private class TeiEmbeddingResponse 
        { 
            [JsonPropertyName("data")]
            public List<TeiDataItem> Data { get; set; } = new(); 
            
            [JsonPropertyName("usage")]
            public TeiUsage? Usage { get; set; }
        }

        private class TeiUsage
        {
            [JsonPropertyName("total_tokens")]
            public long TotalTokens { get; set; }
        }

        private class TeiDataItem 
        { 
            [JsonPropertyName("embedding")]
            public float[] Embedding { get; set; } = Array.Empty<float>();
            
            [JsonPropertyName("index")]
            public int Index { get; set; }
        }
    }
}