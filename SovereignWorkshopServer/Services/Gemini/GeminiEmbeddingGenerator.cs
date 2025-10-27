using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MEA = Microsoft.Extensions.AI;
using Mscc.GenerativeAI;

namespace SovereignWorkshopServer.Services.Gemini;

public sealed class GeminiEmbeddingGenerator : MEA.IEmbeddingGenerator<string, MEA.Embedding<float>>, IDisposable
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly string _apiKey;
    private readonly string _model;

    public IReadOnlyDictionary<string, string> Attributes => new Dictionary<string, string>
    {
        { "Type", "embedding" },
        { "Provider", "Google" },
        { "ModelId", _model }
    };

    public GeminiEmbeddingGenerator(IHttpClientFactory httpClientFactory, string? apiKey = null, string? model = null)
    {
        _httpClientFactory = httpClientFactory;
        _apiKey = apiKey ?? GeminiApiKey;
        _model = model ?? TextEmbeddingModel;
    }

    public async Task<MEA.GeneratedEmbeddings<MEA.Embedding<float>>> GenerateAsync(
        IEnumerable<string> data,
        MEA.EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var embeddings = await GenerateBatchEmbeddingsAsync(data.ToList(), options, cancellationToken);
        return new MEA.GeneratedEmbeddings<MEA.Embedding<float>>(embeddings);
    }

    public async Task<List<MEA.Embedding<float>>> GenerateBatchEmbeddingsAsync(
        IReadOnlyList<string> data,
        MEA.EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);

        var requests = data.Select(d =>
        {
            var requestPayload = new StringBuilder();
            requestPayload.Append("{");
            requestPayload.Append($"\"model\": \"models/{_model}\", ");
            requestPayload.Append($"\"content\": {{\"parts\": [{{\"text\": {JsonSerializer.Serialize(d)}}}]}} ");

            if (options?.AdditionalProperties?.TryGetValue("TaskType", out var tt) == true && tt is TaskType taskTypeValue)
            {
                var taskTypeString = Regex.Replace(taskTypeValue.ToString(), "(?<!^)([A-Z])", "_$1").ToUpperInvariant();
                requestPayload.Append($", \"task_type\": \"{taskTypeString}\"");
            }
            if (options?.Dimensions.HasValue == true)
            {
                requestPayload.Append($", \"output_dimensionality\": {options.Dimensions.Value}");
            }
            requestPayload.Append("}");
            return requestPayload.ToString();
        }).ToList();

        var batchJson = $"{{\"requests\": [{string.Join(",", requests)}]}}";
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{_model}:batchEmbedContents?key={_apiKey}";
        var httpContent = new StringContent(batchJson, Encoding.UTF8, "application/json");

        var httpClient = _httpClientFactory.CreateClient();
        var responseMessage = await httpClient.PostAsync(url, httpContent, cancellationToken);

        if (!responseMessage.IsSuccessStatusCode)
        {
            var errorContent = await responseMessage.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"Request failed with status code {responseMessage.StatusCode}.\nRequest Body: {batchJson}\nResponse Body: {errorContent}");
        }

        var jsonResponse = await responseMessage.Content.ReadAsStringAsync(cancellationToken);
        var doc = JsonDocument.Parse(jsonResponse);
        var root = doc.RootElement;

        var embeddings = new List<MEA.Embedding<float>>();
        if (root.TryGetProperty("embeddings", out var embeddingsElement) && embeddingsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var embeddingElement in embeddingsElement.EnumerateArray())
            {
                if (embeddingElement.TryGetProperty("values", out var valuesElement) && valuesElement.ValueKind == JsonValueKind.Array)
                {
                    var values = valuesElement.EnumerateArray().Select(v => v.GetSingle()).ToArray();
                    embeddings.Add(new MEA.Embedding<float>(values));
                }
            }
        }
        return embeddings;
    }
    
    public object? GetService(Type serviceType, object? serviceKey) => serviceType?.IsInstanceOfType(this) is true ? this : null;

    public void Dispose() { }
}

