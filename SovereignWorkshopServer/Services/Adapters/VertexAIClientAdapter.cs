using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Mscc.GenerativeAI;
using MEA = Microsoft.Extensions.AI;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Responses;
using SovereignWorkshopServer.Utils.Converters;

namespace SovereignWorkshopServer.Services.Adapters;

/// <summary>
/// VertexAIClientAdapter - adapter for Vertex AI / Gemini via the same GenerativeModel surface.
/// Mirrors the GeminiClientAdapter public API so it can be used interchangeably where ILLMClient/ITokenCountingClient are required.
/// </summary>
public sealed class VertexAIClientAdapter : ITokenCountingClient, ILLMClient, IDisposable
{
    private readonly GenerativeModel _client;
    private readonly ILogger<VertexAIClientAdapter> _logger;
    private readonly VertexEmbeddingGenerator? _embeddingGenerator;

    public IReadOnlyDictionary<string, string> Attributes => new Dictionary<string, string>
    {
        { "Type", "chat" },
        { "Provider", "VertexAI" },
        { "ModelId", Model }
    };

    public string Model { get; }
    public string? ProjectId { get; }
    public string? Region { get; }

    public VertexAIClientAdapter(string? projectId = null, string? region = null, string? model = null,
        ILogger<VertexAIClientAdapter>? logger = null, IHttpClientFactory? httpClientFactory = null, VertexEmbeddingGenerator? embeddingGenerator = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        Model = model ?? "gemini-2.5-flash";
        ProjectId = projectId;
        Region = region;

        // Use the Vertex-specific constructor on GenerativeModel via GoogleAI.
        // The library exposes an overload that accepts projectId and region (no API key).
        var vertexAi = new VertexAI(projectId: ProjectId, region: Region, httpClientFactory: httpClientFactory);
        // Use the Vertex-specific constructor that takes projectId, region and model.
        _client = vertexAi.GenerativeModel(model: Model);

        _logger.LogDebug("VertexAIClientAdapter created for Project={Project}, Region={Region}, Model={Model}",
            ProjectId, Region, Model);
        _embeddingGenerator = embeddingGenerator ?? throw new ArgumentNullException(nameof(embeddingGenerator));
    }

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default)
    {
        var options = new MEA.EmbeddingGenerationOptions();
        if (embeddingType == EmbeddingType.Document)
        {
            options.AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "TaskType", Mscc.GenerativeAI.TaskType.RetrievalDocument } };
        }
        else if (embeddingType == EmbeddingType.Query)
        {
            options.AdditionalProperties = new MEA.AdditionalPropertiesDictionary
                { { "TaskType", Mscc.GenerativeAI.TaskType.RetrievalQuery } };
        }

        var embeddings = await _embeddingGenerator.GenerateBatchEmbeddingsAsync(texts.ToList(), options, cancellationToken);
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
        
        // Map prompt settings -> GenerationConfig for Vertex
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
            
            // Do not set stop sequences yet unless explicitly supported and mapped
        }

        var response = await _client.GenerateContent(vendorRequest, null, cancellationToken).ConfigureAwait(false);

        try
        {
            var respId = response?.ResponseId ?? "n/a";
            var candidateFinish = response?.Candidates?.FirstOrDefault()?.FinishReason?.ToString() ?? "Unknown";
            _logger.LogDebug("VertexAI: responseId={RespId}, finishReason={FinishReason}, modelVersion={ModelVersion}",
                respId, candidateFinish, response?.ModelVersion ?? "n/a");
        }
        catch
        {
        }

        return GeminiResponseConverter.ToLLMResponse(response);
    }


    /// <summary>
    /// Convenience helper returning a ServerMessage assistant DTO directly (like Gemini adapter).
    /// </summary>
    public async Task<ServerMessage> GetAssistantServerMessageAsync(
        LLMRequest request,
        Guid sessionId,
        string? ghostIdentity = null,
        string? clientMessageId = null,
        CancellationToken cancellationToken = default)
    {
        var llmResponse = await GetResponseAsync(request, cancellationToken).ConfigureAwait(false);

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
        if (_client == null) throw new InvalidOperationException("Vertex GenerativeModel client unavailable.");
        var response = await _client.GenerateContent(request, requestOptions, cancellationToken).ConfigureAwait(false);
        return response;
    }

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