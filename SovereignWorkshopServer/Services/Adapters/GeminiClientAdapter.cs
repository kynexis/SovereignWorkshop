using System.Collections.Concurrent;
using Mscc.GenerativeAI;
using MEA = Microsoft.Extensions.AI;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Responses;
using SovereignWorkshopServer.Utils.Converters;


namespace SovereignWorkshopServer.Services.Adapters;

public sealed class GeminiClientAdapter : ITokenCountingClient, ILLMClient, IDisposable
{
    private readonly GenerativeModel _client;
    private readonly ILogger<GeminiClientAdapter> _logger;
    private readonly GeminiEmbeddingGenerator _embeddingGenerator;

    public IReadOnlyDictionary<string, string> Attributes => new Dictionary<string, string>
    {
        { "Type", "chat" },
        { "Provider", "Google" },
        { "ModelId", Model }
    };

    public string Model { get; }
    public string ApiKey { get; }

    public GeminiClientAdapter(string? apiKey = null, string? model = null, ILogger<GeminiClientAdapter>? logger = null,
        IHttpClientFactory? httpClientFactory = null, GeminiEmbeddingGenerator? embeddingGenerator = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        Model = model ?? "gemini-pro";
        ApiKey = apiKey ?? string.Empty;

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            throw new InvalidOperationException(
                "Gemini API key is not configured. Please set the GEMINICHAT__APIKEY environment variable.");
        }

        var genAi = new GoogleAI(ApiKey, httpClientFactory: httpClientFactory);
        _client = genAi.GenerativeModel(Model);
        _logger.LogDebug("GeminiClientAdapter created using GoogleAI apiKey. Model={Model}", Model);
        _embeddingGenerator = embeddingGenerator ?? throw new ArgumentNullException(nameof(embeddingGenerator));
    }

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts,
        EmbeddingType embeddingType, CancellationToken cancellationToken = default)
    {
        var options = new MEA.EmbeddingGenerationOptions();
        if (embeddingType == EmbeddingType.Document)
        {
            options.AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "TaskType", TaskType.RetrievalDocument } };
        }
        else if (embeddingType == EmbeddingType.Query)
        {
            options.AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "TaskType", TaskType.RetrievalQuery } };
        }

        // The concrete generator returns MEA.Embedding<float> whose Vector is already ReadOnlyMemory<float>.
        var embeddings =
            await _embeddingGenerator.GenerateBatchEmbeddingsAsync(texts.ToList(), options, cancellationToken);
        return embeddings.Select(e => e.Vector).ToList();
    }

    public async Task<LLMResponse> GetResponseAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        if (_client == null) throw new InvalidOperationException("Vertex GenerativeModel client unavailable.");

        var vendorRequest = new GenerateContentRequest
        {
            Contents = new List<Content>()
        };

        var systemParts = new List<IPart>();
        foreach (var message in request.History ?? Enumerable.Empty<LLMMessage>())
        {
            var role = (message.Role ?? string.Empty).ToLowerInvariant();
            if (role == "system" || role == "developer")
            {
                if (!string.IsNullOrWhiteSpace(message.Content))
                {
                    systemParts.Add(new TextData { Text = message.Content });
                }

                continue;
            }

            var vendorRole = (message.Role ?? string.Empty).ToLowerInvariant() switch
            {
                "assistant" or "model" => "model",
                _ => "user"
            };

            vendorRequest.Contents.Add(new Content
            {
                Role = vendorRole,
                Parts = new List<IPart> { new TextData { Text = message.Content } }
            });
        }

        if (systemParts.Any())
        {
            // Defensive dedupe: remove any system parts that duplicate textual content already present
            // in the main contents (user/assistant) to avoid sending duplicates to the vendor API.
            var contentTexts = new HashSet<string>(vendorRequest.Contents
                    .SelectMany(c => c.Parts ?? Enumerable.Empty<IPart>())
                    .OfType<TextData>()
                    .Select(t => t.Text?.Trim() ?? string.Empty),
                StringComparer.OrdinalIgnoreCase);

            var filteredSystemParts = systemParts
                .OfType<TextData>()
                .Where(p => !string.IsNullOrWhiteSpace(p.Text) && !contentTexts.Contains(p.Text.Trim()))
                .Cast<IPart>()
                .ToList();

            if (filteredSystemParts.Any())
            {
                vendorRequest.SystemInstruction = new Content { Parts = filteredSystemParts };
            }
        }

        vendorRequest.GenerationConfig ??= new GenerationConfig();
        var prompt = request.ModelSettings?.Prompt;
        if (prompt != null)
        {
            if (prompt.Temperature.HasValue)
                vendorRequest.GenerationConfig.Temperature = prompt.Temperature.Value;
            if (prompt.TopP.HasValue)
                vendorRequest.GenerationConfig.TopP = prompt.TopP.Value;
            if (prompt.MaxTokens.HasValue)
                vendorRequest.GenerationConfig.MaxOutputTokens = prompt.MaxTokens.Value;
        }

        var response = await _client.GenerateContent(vendorRequest, null, cancellationToken);

        // Log diagnostic finish reason if present
        try
        {
            var respId = response?.ResponseId ?? "n/a";
            var candidateFinish = response?.Candidates?.FirstOrDefault()?.FinishReason?.ToString() ?? "Unknown";
            _logger.LogDebug("Gemini: responseId={RespId}, finishReason={FinishReason}, modelVersion={ModelVersion}",
                respId, candidateFinish, response?.ModelVersion ?? "n/a");
        }
        catch
        {
        }

        return GeminiResponseConverter.ToLLMResponse(response);
    }

    /// <summary>
    /// Convenience helper that returns a ServerMessage assistant DTO directly
    /// (useful for controllers that want to persist/broadcast the assistant message).
    /// </summary>
    public async Task<ServerMessage> GetAssistantServerMessageAsync(
        LLMRequest request,
        Guid sessionId,
        string? ghostIdentity = null,
        string? clientMessageId = null,
        CancellationToken cancellationToken = default)
    {
        var llmResponse = await GetResponseAsync(request, cancellationToken).ConfigureAwait(false);

        // If we have a vendor response based flow we could avoid extra roundtrips by reusing the vendor response,
        // but here we convert the LLMResponse -> ServerMessage. For richer metadata, consider returning vendor response as well.
        return new ServerMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            SemanticRole = "Assistant",
            Contents = new List<ServerMessageContentPart> { new ServerMessageContentPart(llmResponse.Content) },
            GhostIdentity = ghostIdentity,
            CreatedUtc = DateTime.UtcNow,
            ClientMessageId = null
        };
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

    // Implement new ITokenCountingClient.CountTokensAsync by delegating to GoogleTokenCounter
    public async Task<int> CountTokensAsync(GenerateContentRequest request,
        CancellationToken cancellationToken = default)
    {
        if (_client == null)
            throw new InvalidOperationException("GenerativeModel client is not available for token counting.");
        return await GoogleTokenCounter.CountTokensAsync(_client, request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId,
        CancellationToken cancellationToken = default)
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

                    if (!string.IsNullOrWhiteSpace(p.AttachmentId) || !string.IsNullOrWhiteSpace(p.DataUri) ||
                        !string.IsNullOrWhiteSpace(p.MediaType))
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