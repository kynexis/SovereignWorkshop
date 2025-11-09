using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Mscc.GenerativeAI;
using SovereignWorkshopServer.Configuration;
using SovereignWorkshopServer.Data;
using MEA = Microsoft.Extensions.AI;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Responses;
using SovereignWorkshopServer.Storage;
using SovereignWorkshopServer.Utils.BackgroundQueue;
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
    private readonly IAttachmentStore _attachmentStore;
    private readonly AttachmentsOptions _attachOpts;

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
        ILogger<VertexAIClientAdapter>? logger = null, IHttpClientFactory? httpClientFactory = null,
        VertexEmbeddingGenerator? embeddingGenerator = null,
        IAttachmentStore? attachmentStore = null, AttachmentsOptions? attachOpts = null)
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
        _attachmentStore = attachmentStore ?? throw new ArgumentNullException(nameof(attachmentStore));
        _attachOpts = attachOpts ?? new AttachmentsOptions();
    }

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default)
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
        // Build vendor request content parts. Convert attachment markers into FileData or InlineData.
        foreach (var message in request.History ?? Enumerable.Empty<LLMMessage>())
        {
            var role = (message.Role ?? string.Empty).ToLowerInvariant();
            if (role == "system")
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

            var parts = new List<IPart>();

            // We expect message.Content to include text and possibly our attachment markers like:
            //  "<text> [Attachment:{id}|{mediaType}]"
            // We'll split the content into tokens and translate markers into FileData/InlineData parts.
            if (string.IsNullOrWhiteSpace(message.Content))
            {
                parts.Add(new TextData { Text = string.Empty });
            }
            else
            {
                // naive tokenization: we keep whole content but detect markers and replace them
                // with FileData or InlineData parts. If a marker is embedded in text, keep the surrounding text as TextData.
                var content = message.Content;

                // Simple scan for markers of form: [Attachment:ID|MIMETYPE]
                var idx = 0;
                while (idx < content.Length)
                {
                    var start = content.IndexOf("[Attachment:", idx, StringComparison.OrdinalIgnoreCase);
                    var inlineStart = content.IndexOf("[InlineAttachment:", idx, StringComparison.OrdinalIgnoreCase);
                    int markerPos = -1;
                    bool isInline = false;
                    if (start >= 0 && (inlineStart < 0 || start < inlineStart))
                    {
                        markerPos = start;
                        isInline = false;
                    }
                    else if (inlineStart >= 0)
                    {
                        markerPos = inlineStart;
                        isInline = true;
                    }

                    if (markerPos < 0)
                    {
                        // no more markers, emit the remainder as text
                        var rem = content.Substring(idx).Trim();
                        if (!string.IsNullOrEmpty(rem)) parts.Add(new TextData { Text = rem });
                        break;
                    }

                    // emit any text before the marker
                    if (markerPos > idx)
                    {
                        var textBefore = content.Substring(idx, markerPos - idx).Trim();
                        if (!string.IsNullOrEmpty(textBefore)) parts.Add(new TextData { Text = textBefore });
                    }

                    // find end ']' for the marker
                    var end = content.IndexOf(']', markerPos);
                    if (end < 0)
                    {
                        // malformed marker: emit rest as text and break
                        var rem = content.Substring(markerPos).Trim();
                        if (!string.IsNullOrEmpty(rem)) parts.Add(new TextData { Text = rem });
                        break;
                    }

                    var marker = content.Substring(markerPos + 1, end - markerPos - 1); // without surrounding []
                    // marker like "Attachment:ID|media/type" or "InlineAttachment:media/type"
                    try
                    {
                        if (!isInline && marker.StartsWith("Attachment:", StringComparison.OrdinalIgnoreCase))
                        {
                            var body = marker.Substring("Attachment:".Length);
                            // expected "id|mediaType" or "id"
                            var seg = body.Split('|', 2);
                            var id = seg.Length > 0 ? seg[0].Trim() : string.Empty;
                            var mime = seg.Length > 1 ? seg[1].Trim() : null;

                            if (!string.IsNullOrEmpty(id))
                            {
                                // Resolve metadata via store
                                var meta = _attachmentStore.Get(id);
                                if (meta != null)
                                {
                                    try
                                    {
                                        if (_attachOpts.ServeFilesFromStatic &&
                                            !string.IsNullOrWhiteSpace(meta.RelativePath))
                                        {
                                            // NOTE: For external vendors this URL must be reachable by them.
                                            // Only send FileData when we can produce an absolute HTTP(s) URL.
                                            var candidate =
                                                $"{_attachOpts.BasePath.TrimEnd('/')}/{Uri.EscapeDataString(meta.RelativePath)}";
                                            if (Uri.TryCreate(candidate, UriKind.Absolute, out var candidateUri)
                                                && (candidateUri.Scheme == Uri.UriSchemeHttp ||
                                                    candidateUri.Scheme == Uri.UriSchemeHttps))
                                            {
                                                parts.Add(new FileData
                                                {
                                                    FileUri = candidateUri.AbsoluteUri,
                                                    MimeType = meta.ContentType ?? mime ?? "application/octet-stream"
                                                });
                                            }
                                            else
                                            {
                                                // Fallback to inline bytes when the constructed URL is not publicly reachable
                                                var bytesFallback = await _attachmentStore.ReadAllBytesAsync(meta.Id)
                                                    .ConfigureAwait(false);
                                                if (bytesFallback != null && bytesFallback.Length > 0)
                                                {
                                                    var base64Fallback = Convert.ToBase64String(bytesFallback);
                                                    parts.Add(Part.FromBytes(base64Fallback,
                                                        meta.ContentType ?? mime ?? "application/octet-stream"));
                                                }
                                                else
                                                {
                                                    parts.Add(new TextData { Text = $"[Attachment:{id}]" });
                                                }
                                            }
                                        }
                                        else
                                        {
                                            // Retrieve raw bytes and send as InlineData (base64)
                                            var bytes = await _attachmentStore.ReadAllBytesAsync(meta.Id)
                                                .ConfigureAwait(false);
                                            if (bytes != null && bytes.Length > 0)
                                            {
                                                var base64 = Convert.ToBase64String(bytes);
                                                parts.Add(Part.FromBytes(base64,
                                                    meta.ContentType ?? mime ?? "application/octet-stream"));
                                            }
                                            else
                                            {
                                                parts.Add(new TextData { Text = $"[Attachment:{id}]" });
                                            }
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        _logger.LogWarning(ex,
                                            "Failed to include attachment {Id} for Vertex request; falling back to text marker.",
                                            id);
                                        parts.Add(new TextData { Text = $"[Attachment:{id}]" });
                                    }
                                }
                                else
                                {
                                    // unknown attachment id, keep a marker text
                                    parts.Add(new TextData { Text = $"[Attachment:{id}]" });
                                }
                            }
                        }
                        else if (isInline && marker.StartsWith("InlineAttachment:", StringComparison.OrdinalIgnoreCase))
                        {
                            // It's an inline marker; we can't recover bytes from marker alone.
                            var mime = marker.Substring("InlineAttachment:".Length).Trim();
                            parts.Add(new TextData { Text = $"[InlineAttachment:{mime}]" });
                        }
                        else
                        {
                            // unknown marker type -> emit as text
                            parts.Add(new TextData { Text = $"[{marker}]" });
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex,
                            "Failed to convert attachment marker in Vertex adapter; emitting as text marker.");
                        parts.Add(new TextData { Text = $"[{marker}]" });
                    }

                    idx = end + 1; // continue after marker
                }
            }

            vendorRequest.Contents.Add(new Content
            {
                Role = vendorRole,
                Parts = parts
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
            // ignore
        }
        
        return GoogleResponseConverter.ToLLMResponse(response);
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