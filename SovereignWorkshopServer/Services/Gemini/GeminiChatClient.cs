using System.Collections;
using System.Collections.Concurrent;
using Mscc.GenerativeAI;
using SovereignWorkshopServer.Interfaces.Gemini;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Utils;
using JsonSerializer = System.Text.Json.JsonSerializer;
using SovereignWorkshopServer.Utils.Gemini;

namespace SovereignWorkshopServer.Services.Gemini;

public sealed class GeminiChatClient : ITokenCountingChatClient
{
    /// <summary>
    /// Gets the Gemini model that is used to communicate with.
    /// </summary>
    private GenerativeModel? _client;

    // ADC credential stored when using VertexAI fallback so we can refresh access tokens.
    private readonly GoogleCredential? _googleCredential;

    // The factory we will pass into GenerativeModel so HTTP calls use per-request token refresh.
    private readonly IHttpClientFactory? _injectedHttpClientFactory;
    private readonly Timer? _tokenRefreshTimer;
    private readonly TimeSpan _tokenRefreshInterval = TimeSpan.FromMinutes(55);

    // per-instance token count cache keyed by (model + request hash)
    private readonly ConcurrentDictionary<string, int> _tokenCountCache = new();

    // logger (replace Console.WriteLine with structured logging)
    private readonly ILogger<GeminiChatClient> _logger;

    public string Model { get; }
    public string ApiKey { get; }

    /// <summary>
    /// Creates an instance of the Gemini API client using Google AI Studio API key.
    /// Falls back to VertexAI (project/region) if apiKey is null/empty or client creation fails.
    /// </summary>
    /// <param name="apiKey">API key provided by Google AI Studio (may be null).</param>
    /// <param name="model">Model to use (optional).</param>
    /// <param name="logger">Logger injected from DI.</param>
    public GeminiChatClient(string? apiKey = null, string? model = null, ILogger<GeminiChatClient>? logger = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        Model = model ?? DefaultFlashModel;
        ApiKey = apiKey ?? string.Empty;
        var chosenModel = model ?? DefaultFlashModel;
        try
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                // Try GoogleAI with apiKey first.
                var genAi = new GoogleAI(apiKey);
                _client = genAi.GenerativeModel(chosenModel);
                _logger.LogDebug("SovereignGeminiClient created using GoogleAI apiKey. Model={Model}", chosenModel);
            }
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "GoogleAI initialization failed.");
            _client = null;
        }

        // If _client wasn't initialized with apiKey, attempt VertexAI fallback using env vars.
        if (_client == null)
        {
            if (!string.IsNullOrWhiteSpace(GcpProjectId))
            {
                try
                {
                    // Acquire ADC credential so we can explicitly refresh later or use it inside handler.
                    try
                    {
                        _googleCredential = GoogleCredential.GetApplicationDefaultAsync().GetAwaiter().GetResult();
                    }
                    catch (Exception credEx)
                    {
                        _logger.LogDebug(credEx, "Failed to get ADC credential.");
                    }

                    // Build an IHttpClientFactory that will provide HttpClients which refresh Authorization per-request.
                    IHttpClientFactory? customFactory = null;
                    if (_googleCredential != null)
                    {
                        var handler = new RefreshingAuthHandler(_googleCredential);
                        // Set HttpClient timeout to 3 minutes (180 seconds)
                        customFactory = new SingleClientFactory(handler, timeout: TimeSpan.FromSeconds(180));
                        _injectedHttpClientFactory = customFactory;
                    }

                    // Pass the factory into the VertexAI ctor (preferred) so it is used when building GenerativeModel.
                    var genAi = customFactory != null
                        ? new VertexAI(projectId: GcpProjectId, region: GcpRegion, endpointId: null, apiVersion: null,
                            httpClientFactory: customFactory)
                        : new VertexAI(projectId: GcpProjectId, region: GcpRegion);

                    _client = genAi.GenerativeModel(chosenModel);
                    _logger.LogDebug(
                        "SovereignGeminiClient created using VertexAI fallback. Project={ProjectId}, Region={Region}, Model={Model}",
                        GcpProjectId, GcpRegion, chosenModel);


                    // Start a periodic timer to refresh ADC token if we have a credential.
                    if (_googleCredential != null)
                    {
                        // Schedule the timer to call RefreshAdcToken periodically.
                        _tokenRefreshTimer = new Timer(
                            async void (_) =>
                            {
                                try
                                {
                                    await RefreshAdcTokenAsync().ConfigureAwait(false);
                                }
                                catch (Exception tEx)
                                {
                                    _logger.LogWarning(tEx, "ADC token refresh timer callback failed.");
                                }
                            },
                            null,
                            _tokenRefreshInterval,
                            _tokenRefreshInterval);
                    }
                }
                catch (Exception e)
                {
                    _logger.LogDebug(e, "VertexAI fallback failed.");
                    _client = null;
                }
            }
            else
            {
                _logger.LogDebug("No GEMINI_API_KEY and no GCP_PROJECT_ID available for VertexAI fallback.");
            }
        }

        if (_client == null)
        {
            // Keep behavior explicit: throw so failures are visible during debugging.
            throw new InvalidOperationException("Failed to initialize Gemini client via API key or VertexAI fallback.");
        }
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

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<GhostChatMessageDto> messages,
        string? conversationId, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;

        var contents = messages.Select(dto =>
        {
            // Build parts from textual content and include lightweight placeholders for attachments so token
            // counting accounts for them but we don't embed full base64/data in the request.
            var parts = new List<IPart>();

            // Add each text part as usual
            if (dto.Contents != null)
            {
                foreach (var p in dto.Contents)
                {
                    if (!string.IsNullOrWhiteSpace(p.Text))
                    {
                        parts.Add(new TextData { Text = p.Text });
                    }

                    // If the part refers to an attachment (client-side attachmentId or dataUri), add a short placeholder.
                    // This ensures token counting includes a small footprint for attachments without embedding binary data.
                    if (!string.IsNullOrWhiteSpace(p.AttachmentId) || !string.IsNullOrWhiteSpace(p.DataUri) ||
                        !string.IsNullOrWhiteSpace(p.MediaType))
                    {
                        // Use an intentionally small, predictable tokenizable placeholder.
                        var placeholder = $"[attachment:{(p.AttachmentId ?? p.MediaType ?? "file")}]";
                        parts.Add(new TextData { Text = placeholder });
                    }
                }
            }

            // If there were no textual nor attachment parts, include an empty text part to avoid zero-length contents.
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
            _logger.LogWarning(ex, "Token counting failed in GeminiSummarizer; falling back to length heuristic.");
            var approx = string.Join("\n", messages.SelectMany(m => m.Contents.Select(c => c.Text ?? string.Empty)));
            // Estimate includes attachments as small placeholders: add a small amount per attachment
            var attachmentCount = messages.Sum(m => m.Contents.Count(p =>
                !string.IsNullOrWhiteSpace(p.AttachmentId) || !string.IsNullOrWhiteSpace(p.DataUri) ||
                !string.IsNullOrWhiteSpace(p.MediaType)));
            var approxWithAttachments =
                approx.Length + (attachmentCount * 32); // rough additional char cost per attachment
            return Math.Max(1, approxWithAttachments / 4);
        }
    }

    // expose a method to clear cache for this instance (not required, but useful).
    public void ClearTokenCountCache() => TokenCounter.ClearCache();

    // Helper: try to map arbitrary object -> Mscc.GenerativeAI.SafetySetting
    private static SafetySetting? MapToSafetySetting(object? item)
    {
        if (item is null) return null;

        // Already the correct type
        if (item is SafetySetting ss) return ss;

        try
        {
            // If the caller passed a JsonElement, Dictionary, anonymous object, or strongly-typed DTO,
            // serializing then deserializing is a pragmatic way to map shapes without many special cases.
            var json = JsonSerializer.Serialize(item);
            var deserialized = JsonSerializer.Deserialize<SafetySetting>(json);
            return deserialized;
        }
        catch
        {
            // best-effort: return null on failure (caller will skip unmapped items)
            return null;
        }
    }

    public void Dispose()
    {
        try
        {
            _tokenRefreshTimer?.Dispose();
        }
        catch
        {
            /* ignore */
        }

        if (_client is not IDisposable disp) return;
        try
        {
            disp.Dispose();
        }
        catch
        {
            /* ignore */
        }
    }

    // Calls the ADC credential refresh (GetAccessTokenForRequestAsync triggers refresh if needed).
    private async Task RefreshAdcTokenAsync()
    {
        try
        {
            switch (_googleCredential)
            {
                case null:
                    return;
                // GetAccessTokenForRequestAsync will trigger a refresh when necessary.
                // Optionally provide an audience/uri for request; null is fine for standard OAuth2 access token.
                case ITokenAccess tokenAccess:
                {
                    var token = await tokenAccess.GetAccessTokenForRequestAsync(null, CancellationToken.None)
                        .ConfigureAwait(false);
                    break;
                }
            }

            // token is a string (the access token). Logging for diagnostics is OK but avoid writing secrets in prod logs.
            Console.WriteLine("[DEBUG] ADC access token refreshed successfully.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DEBUG] ADC token refresh failed: {ex.Message}");
            // If refresh fails repeatedly, you can optionally recreate the _client here as a fallback:
            // await RefreshClientAsync().ConfigureAwait(false);
        }
    }
}