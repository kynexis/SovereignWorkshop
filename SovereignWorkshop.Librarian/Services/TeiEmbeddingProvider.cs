using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Librarian.Services.Services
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
                
                // Simple deserialization since the format is guaranteed by TEI
                var response = JsonSerializer.Deserialize<TeiEmbeddingResponse>(json);

                if (response == null || response.Data == null)
                {
                    throw new InvalidOperationException("Failed to parse TEI embedding response.");
                }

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
            public List<TeiDataItem> Data { get; set; } = new(); 
            public long UsageTotalTokens { get; set; } // Optional, useful for logging.
        }

        private class TeiDataItem 
        { 
            public float[] Embedding { get; set; } = Array.Empty<float>();
            public int Index { get; set; }
        }
    }
}