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

namespace SovereignWorkshop.Librarian.Services;

public class OllamaEmbeddingProvider : IEmbeddingProvider
{
    private readonly HttpClient _http;
    private readonly ILogger<OllamaEmbeddingProvider> _logger;
    private readonly string _model;

    public OllamaEmbeddingProvider(HttpClient http, IConfiguration cfg, ILogger<OllamaEmbeddingProvider> logger)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger;
        _model = cfg["Ollama:Archivist:EmbeddingModel"] ?? "mxbai-embed-large";
    }

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default)
    {
        var input = texts.ToArray();
        if (input.Length == 0) return Array.Empty<ReadOnlyMemory<float>>();

        try
        {
            // Example OpenAI-style request for embeddings; adjust keys to the Ollama API you run.
            var payload = new { model = _model, input = input };
            
            _logger.LogDebug("OllamaEmbeddingProvider: Requesting embeddings model={Model} inputsCount={Count}", _model, input.Length);
            _logger.LogDebug("OllamaEmbeddingProvider: Payload preview: {PayloadPreview}", JsonSerializer.Serialize(new { model = _model, input = input.Take(1) }));
            var resp = await _http.PostAsJsonAsync("/v1/embeddings", payload, cancellationToken).ConfigureAwait(false);

            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogDebug("OllamaEmbeddingProvider: Response status={Status} bodyPreview={BodyPreview}", resp.StatusCode, json?.Length > 1000 ? json.Substring(0,1000) + "..." : json);

            // Try parse common responses: { "data": [ { "embedding": [ ... ] }, ... ] }
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var outList = new List<ReadOnlyMemory<float>>();

            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    // common shapes: embedding or values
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

            // Fallback: look for top-level array numeric arrays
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

            return outList;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "OllamaEmbeddingProvider: failed to generate embeddings");
            throw;
        }
    }
}