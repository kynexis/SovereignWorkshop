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

namespace SovereignWorkshop.Librarian.Services
{
    public class LlamaServerEmbeddingProvider : IEmbeddingProvider
    {
        private readonly HttpClient _http;
        private readonly ILogger<LlamaServerEmbeddingProvider> _logger;
        private readonly string _model;

        public LlamaServerEmbeddingProvider(IHttpClientFactory httpFactory, IConfiguration cfg, ILogger<LlamaServerEmbeddingProvider> logger)
        {
            _http = httpFactory.CreateClient("LlamaServer.Archivist.Embedding");
            _logger = logger;
            // prefer explicit config path for archivist embed model fallback to Local if needed
            _model = cfg["LlamaServer:Archivist:EmbeddingModel"] ?? "Qwen3-Embedding-0.6B-f16.gguf";
        }

        public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default)
        {
            var input = texts.ToArray();
            if (input.Length == 0) return Array.Empty<ReadOnlyMemory<float>>();

            try
            {
                var payload = new { model = _model, input = input };
                _logger.LogDebug("LlamaServerEmbeddingProvider: requesting embeddings model={Model} count={Count}", _model, input.Length);

                // endpoint can be /v1/embeddings or whatever your llama-server exposes for embeddings
                var resp = await _http.PostAsJsonAsync("/v1/embeddings", payload, cancellationToken).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var outList = new List<ReadOnlyMemory<float>>();

                // Try common shapes { data: [ { embedding: [...] } ] }
                if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in data.EnumerateArray())
                    {
                        if (item.TryGetProperty("embedding", out var emb) && emb.ValueKind == JsonValueKind.Array)
                        {
                            var arr = emb.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                            outList.Add(new ReadOnlyMemory<float>(arr));
                            continue;
                        }

                        if (item.TryGetProperty("values", out var vals) && vals.ValueKind == JsonValueKind.Array)
                        {
                            var arr = vals.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                            outList.Add(new ReadOnlyMemory<float>(arr));
                            continue;
                        }
                    }
                }

                // Fallback to top-level array of numeric arrays
                if (outList.Count == 0 && root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in root.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Array)
                        {
                            var arr = item.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                            outList.Add(new ReadOnlyMemory<float>(arr));
                        }
                    }
                }

                // If still empty, log and throw to expose mis-shapen responses
                if (outList.Count == 0)
                {
                    _logger.LogError("LlamaServerEmbeddingProvider: unexpected embedding response shape: {BodyPreview}", json.Length > 1000 ? json.Substring(0, 1000) + "..." : json);
                    throw new InvalidOperationException("Failed to parse embeddings from LlamaServer response.");
                }

                return outList;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LlamaServerEmbeddingProvider: failed to generate embeddings");
                throw;
            }
        }
    }
}