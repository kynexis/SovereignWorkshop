using System.Collections.Concurrent;
using Mscc.GenerativeAI;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Interfaces.Gemini;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Utils.Gemini;

namespace SovereignWorkshopServer.Services.Gemini;

public sealed class GeminiChatClient : ITokenCountingChatClient, ILLMClient, IDisposable
{
    private readonly GenerativeModel _client;
    private readonly ILogger<GeminiChatClient> _logger;

    public string Model { get; }
    public string ApiKey { get; }

    public GeminiChatClient(string? apiKey = null, string? model = null, ILogger<GeminiChatClient>? logger = null, IHttpClientFactory? httpClientFactory = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        Model = model ?? "gemini-2.5-flash";
        ApiKey = apiKey ?? string.Empty;

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            throw new InvalidOperationException("Gemini API key is not configured. Please set the GEMINICHAT__APIKEY environment variable.");
        }

        var genAi = new GoogleAI(ApiKey, httpClientFactory: httpClientFactory);
        _client = genAi.GenerativeModel(Model);
        _logger.LogDebug("GeminiChatClient created using GoogleAI apiKey. Model={Model}", Model);
    }

    public async Task<LLMResponse> GetResponseAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        if (_client == null) throw new InvalidOperationException();

        var geminiRequest = new GenerateContentRequest();
        foreach (var message in request.History)
        {
            geminiRequest.Contents.Add(new Content
            {
                Role = message.Role,
                Parts = new List<IPart> { new TextData { Text = message.Content } }
            });
        }

        var response = await _client.GenerateContent(geminiRequest, null, cancellationToken);
        var content = response.Candidates.FirstOrDefault()?.Content?.Parts.FirstOrDefault()?.Text ?? string.Empty;

        return new LLMResponse { Content = content };
    }

    public async Task<GenerateContentResponse> GetResponseAsync(
        GenerateContentRequest request,
        RequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (_client == null) throw new InvalidOperationException();

        var response = await _client.GenerateContent(request, requestOptions, cancellationToken);
        return response;
    }

    public async Task<int> CountTokensAsync(GenerateContentRequest request,
        CancellationToken cancellationToken = default)
    {
        if (_client == null)
            throw new InvalidOperationException("GenerativeModel client is not available for token counting.");
        return await TokenCounter.CountTokensAsync(_client, request, cancellationToken);
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<GhostChatMessageDto> messages, string? conversationId, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;

        var contents = messages.Select(dto =>
        {
            var parts = new List<IPart>();
            if (dto.Contents != null)
            {
                foreach (var p in dto.Contents)
                {
                    if (!string.IsNullOrWhiteSpace(p.Text))
                    {
                        parts.Add(new TextData { Text = p.Text });
                    }
                    if (!string.IsNullOrWhiteSpace(p.AttachmentId) || !string.IsNullOrWhiteSpace(p.DataUri) || !string.IsNullOrWhiteSpace(p.MediaType))
                    {
                        var placeholder = $"[attachment:{(p.AttachmentId ?? p.MediaType ?? "file")}]";
                        parts.Add(new TextData { Text = placeholder });
                    }
                }
            }
            if (parts.Count == 0) parts.Add(new TextData { Text = string.Empty });

            return new Content
            {
                Role = dto.SemanticRole?.Equals("user", StringComparison.OrdinalIgnoreCase) ?? false ? "user" : "model",
                Parts = parts
            };
        }).ToList();

        var request = new GenerateContentRequest { Contents = contents };

        try
        {
            return await CountTokensAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Token counting failed; falling back to length heuristic.");
            var approx = string.Join("\n", messages.SelectMany(m => m.Contents.Select(c => c.Text ?? string.Empty)));
            var attachmentCount = messages.Sum(m => m.Contents.Count(p =>
                !string.IsNullOrWhiteSpace(p.AttachmentId) || !string.IsNullOrWhiteSpace(p.DataUri) ||
                !string.IsNullOrWhiteSpace(p.MediaType)));
            var approxWithAttachments = approx.Length + (attachmentCount * 32);
            return Math.Max(1, approxWithAttachments / 4);
        }
    }

    public void Dispose()
    {
        if (_client is IDisposable disp)
        {
            disp.Dispose();
        }
    }
}