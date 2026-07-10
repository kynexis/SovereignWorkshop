using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Adapters;

/// <summary>
/// Minimal Ollama HTTP chat adapter. Posts a simple JSON body to /api/chat (or /api/v1/chat depending on Ollama)
/// and returns the response content as a single string. Maps ModelSettings.Prompt to Ollama's snake_case parameters:
/// - seed -> seed
/// - top_k -> top_k
/// - top_p -> top_p
/// - num_predict -> num_predict
/// - temperature -> temperature
/// - stop -> stop (as array)
/// </summary>
public class OllamaChatAdapter : ILLMClient
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<OllamaChatAdapter> _logger;
    private readonly IConfiguration _config;
    private readonly string _clientName;

    public OllamaChatAdapter(IHttpClientFactory httpFactory, ILogger<OllamaChatAdapter> logger, IConfiguration config, string clientName = "Ollama.Local")
    {
        _httpFactory = httpFactory ?? throw new ArgumentNullException(nameof(httpFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _clientName = clientName;
    }

    private HttpClient Client => _httpFactory.CreateClient(_clientName);

    public IReadOnlyDictionary<string, string> Attributes { get; }

    public async Task<LLMResponse> GetResponseAsync(LLMRequest request, CancellationToken cancellationToken = default)
{
    if (request == null) throw new ArgumentNullException(nameof(request));

    var sys = request.History.FirstOrDefault(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))?.Content ?? string.Empty;
    var user = string.Join("\n\n", request.History.Where(m => !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase)).Select(m => $"{m.Role.ToUpperInvariant()}: {m.Content}"));
    var promptText = (sys + "\n\n" + user).Trim();

    var p = request.ModelSettings?.Prompt;

    // Build Ollama-style request body (snake_case keys)
    var body = new Dictionary<string, object?>
    {
        { "model", p?.Metadata?["model"] ?? _config["Ollama:Local:ChatModel"] ?? _config["Ollama:Archivist:ChatModel"] },
        { "prompt", promptText },
        { "temperature", p?.Temperature },
        { "top_p", p?.TopP },
        { "top_k", p?.TopK },
        { "num_predict", p?.NumPredict ?? p?.MaxTokens },
        { "seed", p?.Seed },
        { "stop", p?.Stop },
        { "format", "json" } // request structured JSON output from model when possible
    };

    var pruned = body.Where(kv => kv.Value != null)
                     .ToDictionary(kv => kv.Key, kv => kv.Value);

    try
    {
        _logger.LogDebug("OllamaChatAdapter: POST /api/generate keys={Keys}", string.Join(",", pruned.Keys));
        // Use /api/generate to request a single generation (non-streaming). Adjust path if your Ollama uses a different endpoint.
        var resp = await Client.PostAsJsonAsync("/api/generate", pruned, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("OllamaChatAdapter: non-success {StatusCode} from Ollama", resp.StatusCode);
            return new LLMResponse { Content = string.Empty };
        }

        var raw = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        // Best-effort parse: Ollama may return a JSON object with nested result fields.
        // Try to extract the generated text if present; otherwise return raw body.
        try
        {
            using var doc = JsonDocument.Parse(raw);
            // Common shapes:
            // 1) { "results": [ { "content": "..." }, ... ] }
            // 2) { "result": "..."} or { "generated": "..." }
            // 3) { "outputs": [ { "text": "..." } ] }
            // 4) For Ollama /api/generate sometimes: { "id": "...", "result": [{"id":"...","generated":"..."}], ... }
            // We'll probe a few known paths.

            // 1) results[0].content
            if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
            {
                var first = results[0];
                if (first.TryGetProperty("content", out var contentElem))
                {
                    var contentStr = contentElem.ValueKind == JsonValueKind.String ? contentElem.GetString() : contentElem.ToString();
                    return new LLMResponse { Content = contentStr ?? raw };
                }
                // fallback: first.generated or first.text
                if (first.TryGetProperty("generated", out var gen)) return new LLMResponse { Content = gen.GetString() ?? raw };
                if (first.TryGetProperty("text", out var textElem)) return new LLMResponse { Content = textElem.GetString() ?? raw };
            }

            // 2) top-level "result" as string or array
            if (doc.RootElement.TryGetProperty("result", out var resultElem))
            {
                if (resultElem.ValueKind == JsonValueKind.String)
                    return new LLMResponse { Content = resultElem.GetString() ?? raw };

                if (resultElem.ValueKind == JsonValueKind.Array && resultElem.GetArrayLength() > 0)
                {
                    var item = resultElem[0];
                    if (item.ValueKind == JsonValueKind.String) return new LLMResponse { Content = item.GetString() ?? raw };
                    if (item.TryGetProperty("generated", out var g)) return new LLMResponse { Content = g.GetString() ?? raw };
                }
            }

            // 3) top-level "generated" or "generated_text"
            if (doc.RootElement.TryGetProperty("generated", out var generatedElem))
                return new LLMResponse { Content = generatedElem.GetString() ?? raw };
            if (doc.RootElement.TryGetProperty("generated_text", out var genTextElem))
                return new LLMResponse { Content = genTextElem.GetString() ?? raw };

            // 4) outputs[0].text
            if (doc.RootElement.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array && outputs.GetArrayLength() > 0)
            {
                var out0 = outputs[0];
                if (out0.TryGetProperty("text", out var text0)) return new LLMResponse { Content = text0.GetString() ?? raw };
            }

            // If we reached here, return the raw body (developer can inspect)
            return new LLMResponse { Content = raw };
        }
        catch (JsonException)
        {
            // Not JSON — return raw text
            return new LLMResponse { Content = raw };
        }
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "OllamaChatAdapter: request failed");
        throw;
    }
}

    public IAsyncEnumerable<string> StreamChatAsync(LLMRequest request, CancellationToken ct = default)
    {
        throw new NotImplementedException();
    }

    public Task<StreamingResponse> StreamWithToolExtractionAsync(LLMRequest request, Action<string> onToken, Action<string> onThinkingToken, CancellationToken ct = default)
    {
        throw new NotImplementedException();
    }

    // Minimal token counting fallback - rely on existing ITokenCountingClient elsewhere
    public Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        // Simple heuristic; real counting is handled elsewhere
        var totalChars = messages?.SelectMany(m => m.Contents).Sum(p => p.Text?.Length ?? 0) ?? 0;
        var estimated = (int)Math.Ceiling(totalChars / 4.0);
        return Task.FromResult(estimated);
    }
}