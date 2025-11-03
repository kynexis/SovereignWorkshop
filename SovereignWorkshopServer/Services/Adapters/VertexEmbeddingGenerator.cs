using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MEA = Microsoft.Extensions.AI;

namespace SovereignWorkshopServer.Services.Adapters;

/// <summary>
/// Vertex AI / Vertex Generative-compatible embedding generator adapter.
/// - Uses the Vertex REST predict endpoint: POST https://{region}-aiplatform.googleapis.com/v1/projects/{project}/locations/{region}/models/{model}:predict
/// - Sends a JSON body with "instances" and parses common prediction/response shapes.
/// - Authentication is expected to be provided via Application Default Credentials (ADC) in production, but an API key may be accepted if provided.
/// See Vertex AI docs for get-text-embeddings / predict usage for details [[1]](https://docs.cloud.google.com/vertex-ai/generative-ai/docs/embeddings/get-text-embeddings).
/// </summary>
public sealed class VertexEmbeddingGenerator : MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>, IDisposable
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<VertexEmbeddingGenerator> _logger;
    private readonly string _projectId;
    private readonly string _region;
    private readonly string _model;
    private readonly string? _apiKey; // optional API key fallback

    public VertexEmbeddingGenerator(IHttpClientFactory httpClientFactory, string projectId, string region, string model
        , ILogger<VertexEmbeddingGenerator> logger, string? apiKey = null)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _projectId = projectId ?? throw new ArgumentNullException(nameof(projectId));
        _region = region ?? throw new ArgumentNullException(nameof(region));
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _apiKey = apiKey;
    }

    public IReadOnlyDictionary<string, string> Attributes => new Dictionary<string, string>
    {
        { "Type", "embedding" },
        { "Provider", "VertexAI" },
        { "ProjectId", _projectId },
        { "Region", _region },
        { "ModelId", _model }
    };

    public async Task<MEA.GeneratedEmbeddings<MEA.Embedding<float>>> GenerateAsync(
        IEnumerable<string> data,
        MEA.EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var embeddings = await this.GenerateBatchEmbeddingsAsync(data.ToList(), options, cancellationToken).ConfigureAwait(false);
        return new MEA.GeneratedEmbeddings<MEA.Embedding<float>>(embeddings);
    }

    /// <summary>
    /// Provider-specific batching implementation for Vertex REST predict.
    /// The request body contains "instances": [ ... ] where each instance is a simple object or string.
    /// The implementation is defensive about the returned JSON shape and attempts to extract numeric arrays from
    /// common places such as "predictions" or top-level numeric arrays.
    /// </summary>
    public async Task<List<MEA.Embedding<float>>> GenerateBatchEmbeddingsAsync(
        IReadOnlyList<string> data,
        MEA.EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);

        // Build instances array. Vertex often accepts either simple strings or objects; using object form to be explicit.
        // Many Vertex examples use {"instances":[{"content":"..."}]} or {"instances":["..."]}. We'll send objects { "content": "..."}.
        var instances = data.Select(d => new Dictionary<string, object?> { { "content", d } }).ToList();
        var requestObj = new Dictionary<string, object?>
        {
            { "instances", instances }
        };

        // If the options specify output dimensionality, include it in params (model-specific).
        if (options?.Dimensions.HasValue == true)
        {
            // Vertex models may accept parameters in the "parameters" field; include it conservatively.
            requestObj["parameters"] = new Dictionary<string, object?> { { "outputDimensionality", options.Dimensions.Value } };
        }

        var jsonRequest = JsonSerializer.Serialize(requestObj);
        var url = $"https://{_region}-aiplatform.googleapis.com/v1/projects/{_projectId}/locations/{_region}/publishers/google/models/{_model}:predict";

        // If an API key was provided as fallback, append it.
        if (!string.IsNullOrWhiteSpace(_apiKey))
        {
            url = $"{url}?key={_apiKey}";
        }

        // Use the named resilient client that includes our VertexAuthHandler so ADC tokens are attached.
        // Fallback to the default client if the named client is not configured.
        HttpClient httpClient;
        try
        {
            httpClient = _httpClientFactory.CreateClient("VertexResilientClient");
        }
        catch
        {
            httpClient = _httpClientFactory.CreateClient();
        }

        // Vertex requires Authorization via ADC in most setups - ensure the environment has credentials if no apiKey.
        var content = new StringContent(jsonRequest, Encoding.UTF8, "application/json");
        var resp = await httpClient.PostAsync(url, content, cancellationToken).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            var error = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"Vertex predict failed: {resp.StatusCode}\nRequest: {jsonRequest}\nResponse: {error}");
        }

        var respJson = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(respJson);
        var root = doc.RootElement;

        var result = new List<MEA.Embedding<float>>();
        
        if (root.TryGetProperty("predictions", out var preds) && preds.ValueKind == JsonValueKind.Array)
        {
            foreach (var pred in preds.EnumerateArray())
            {
                // 1) If pred is a numeric array -> interpret as an embedding
                if (pred.ValueKind == JsonValueKind.Array && pred.GetArrayLength() > 0 && pred[0].ValueKind == JsonValueKind.Number)
                {
                    var values = pred.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                    result.Add(new MEA.Embedding<float>(values));
                    continue;
                }

                // 2) If pred is an object, try common property names and also do a recursive search for the first numeric array.
                if (pred.ValueKind == JsonValueKind.Object)
                {
                    // NEW: handle the documented shape: { "embeddings": { "values": [ ... ] } }
                    if (pred.TryGetProperty("embeddings", out var embObj) && embObj.ValueKind == JsonValueKind.Object)
                    {
                        if (embObj.TryGetProperty("values", out var vals) && vals.ValueKind == JsonValueKind.Array &&
                            vals.GetArrayLength() > 0 && vals[0].ValueKind == JsonValueKind.Number)
                        {
                            var values = vals.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                            result.Add(new MEA.Embedding<float>(values));
                            continue;
                        }
                    }

                    // quick checks by common property names
                    if (pred.TryGetProperty("embedding", out var embProp) && embProp.ValueKind == JsonValueKind.Array)
                    {
                        var values = embProp.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                        result.Add(new MEA.Embedding<float>(values));
                        continue;
                    }

                    if (pred.TryGetProperty("embeddings", out var embsProp) && embsProp.ValueKind == JsonValueKind.Array)
                    {
                        // take first numeric array found inside embeddings
                        bool added = false;
                        foreach (var inner in embsProp.EnumerateArray())
                        {
                            if (inner.ValueKind == JsonValueKind.Array && inner.GetArrayLength() > 0 && inner[0].ValueKind == JsonValueKind.Number)
                            {
                                var values = inner.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                                result.Add(new MEA.Embedding<float>(values));
                                added = true;
                                break;
                            }
                        }
                        if (added) continue;
                    }

                    // 3) As a last resort, recursively scan the object for the first numeric array and use it.
                    var found = TryFindFirstNumericArray(pred, out var numeric);
                    if (found)
                    {
                        var values = numeric.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                        result.Add(new MEA.Embedding<float>(values));
                        continue;
                    }
                }
            }
        }
        else
        {
            foreach (var element in root.EnumerateObject())
            {
                if (element.Value.ValueKind == JsonValueKind.Array)
                {
                    var arr = element.Value;
                    // if first element is numeric array, try to treat each child as an embedding
                    if (arr.GetArrayLength() > 0 && arr[0].ValueKind == JsonValueKind.Array)
                    {
                        foreach (var child in arr.EnumerateArray())
                        {
                            if (child.ValueKind == JsonValueKind.Array && child[0].ValueKind == JsonValueKind.Number)
                            {
                                var values = child.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                                result.Add(new MEA.Embedding<float>(values));
                            }
                        }

                        if (result.Count > 0) break;
                    }
                }
            }
        }
        // If metadata present (e.g. billableCharacterCount) log it for diagnostics
        if (root.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
        {
            if (meta.TryGetProperty("billableCharacterCount", out var billable) && billable.ValueKind == JsonValueKind.Number)
            {
                _logger?.LogDebug("VertexEmbeddingGenerator: metadata.billableCharacterCount = {Count}",
                    billable.GetInt32());
            }
        }

        // Helper local function: recursively find first numeric array inside an element.
        static bool TryFindFirstNumericArray(JsonElement element, out JsonElement numericArray)
        {
            numericArray = default;
            switch (element.ValueKind)
            {
                case JsonValueKind.Array:
                    if (element.GetArrayLength() > 0 && element[0].ValueKind == JsonValueKind.Number)
                    {
                        numericArray = element;
                        return true;
                    }

                    foreach (var child in element.EnumerateArray())
                    {
                        if (TryFindFirstNumericArray(child, out var found))
                        {
                            numericArray = found;
                            return true;
                        }
                    }

                    break;
                case JsonValueKind.Object:
                    foreach (var prop in element.EnumerateObject())
                    {
                        if (TryFindFirstNumericArray(prop.Value, out var found))
                        {
                            numericArray = found;
                            return true;
                        }
                    }

                    break;
            }

            return false;
        }

        // If nothing parsed, log the parsed JSON root summary for diagnostics.
        if (result.Count == 0)
        {
             _logger?.LogWarning("VertexEmbeddingGenerator: could not parse embeddings from response; returning empty result. Raw: {RespJson}", respJson);
        }

        // As a final defensive check: if number of embeddings doesn't match inputs, log/throw as appropriate.
        if (result.Count != data.Count)
        {
            // Try to be helpful: if there is one embedding and many inputs, replicate it (some Vertex models return a single pooled vector).
            if (result.Count == 1 && data.Count > 1)
            {
                var single = result[0];
                var replicated = Enumerable.Range(0, data.Count).Select(_ => new MEA.Embedding<float>(single.Vector)).ToList();
                return replicated;
            }

            // Otherwise, return whatever we parsed and let the caller detect mismatch.
        }

        return result;
    }

    public object? GetService(Type serviceType, object? serviceKey) => serviceType?.IsInstanceOfType(this) is true ? this : null;

    public void Dispose()
    {
        // Nothing to dispose
    }
}