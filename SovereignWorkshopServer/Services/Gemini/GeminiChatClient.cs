using System.Collections;
using System.Collections.Concurrent;
using Mscc.GenerativeAI;
using SovereignWorkshopServer.Interfaces.Gemini;
using SovereignWorkshopServer.Utils;
using JsonSerializer = System.Text.Json.JsonSerializer;
using SovereignWorkshopServer.Utils.Gemini;

namespace SovereignWorkshopServer.Services.Gemini;

public sealed class GeminiChatClient : ITokenCountingChatClient
{
    private const string ProviderName = "Gemini";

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

    // TODO FEATURE: LOCAL CHAT CLIENT
    // Creates a new instance of the <see cref="GeminiChatClient"/> class for the specified Gemini API client.
    // public GeminiLocalChatClient(GenerativeModel client)
    //  {
    //    _client = client ?? throw new ArgumentNullException(nameof(client));
    //  }

    /// <summary>
    /// Creates an instance of the Gemini API client using Google AI Studio API key.
    /// Falls back to VertexAI (project/region) if apiKey is null/empty or client creation fails.
    /// </summary>
    /// <param name="apiKey">API key provided by Google AI Studio (may be null).</param>
    /// <param name="model">Model to use (optional).</param>
    public GeminiChatClient(string? apiKey = null, string? model = null)
    {
        var chosenModel = model ?? DefaultFlashModel;
        try
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                // Try GoogleAI with apiKey first.
                var genAi = new GoogleAI(apiKey);
                _client = genAi.GenerativeModel(chosenModel);
                Console.WriteLine(
                    $"[DEBUG] SovereignGeminiClient created using GoogleAI apiKey. Model={chosenModel}");
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"[DEBUG] GoogleAI initialization failed: {e.Message}");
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
                        Console.WriteLine($"[DEBUG] Failed to get ADC credential: {credEx.Message}");
                    }

                    // Build an IHttpClientFactory that will provide HttpClients which refresh Authorization per-request.
                    IHttpClientFactory? customFactory = null;
                    if (_googleCredential != null)
                    {
                        var handler = new RefreshingAuthHandler(_googleCredential);
                        // Set HttpClient timeout to 1 minutes (60 seconds)
                        customFactory = new SingleClientFactory(handler, timeout: TimeSpan.FromSeconds(60));
                        _injectedHttpClientFactory = customFactory;
                    }

                    // Pass the factory into the VertexAI ctor (preferred) so it is used when building GenerativeModel.
                    var genAi = customFactory != null
                        ? new VertexAI(projectId: GcpProjectId, region: GcpRegion, endpointId: null, apiVersion: null,
                            httpClientFactory: customFactory)
                        : new VertexAI(projectId: GcpProjectId, region: GcpRegion);

                    _client = genAi.GenerativeModel(chosenModel);
                    Console.WriteLine(
                        $"[DEBUG] SovereignGeminiClient created using VertexAI fallback. Project={GcpProjectId}, Region={GcpRegion}, Model={chosenModel}");


                    // Start a periodic timer to refresh ADC token if we have a credential.
                    if (_googleCredential != null)
                    {
                        // Schedule the timer to call RefreshAdcToken periodically.
                        _tokenRefreshTimer = new Timer(
                            async void (_) => { await RefreshAdcTokenAsync().ConfigureAwait(false); },
                            null,
                            _tokenRefreshInterval,
                            _tokenRefreshInterval);
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[DEBUG] VertexAI fallback failed: {e.Message}");
                    _client = null;
                }
            }
            else
            {
                Console.WriteLine("[DEBUG] No GEMINI_API_KEY and no GCP_PROJECT_ID available for VertexAI fallback.");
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

    public async Task<int> CountTokensAsync(GenerateContentRequest request, CancellationToken cancellationToken = default)
    {
        if (_client == null) throw new InvalidOperationException("GenerativeModel client is not available for token counting.");
        return await TokenCounter.CountTokensAsync(_client, request, cancellationToken);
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