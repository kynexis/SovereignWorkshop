using System.Collections;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Google.Apis.Auth.OAuth2;
using Mscc.GenerativeAI;
using JsonSerializer = System.Text.Json.JsonSerializer;
using MEA = Microsoft.Extensions.AI;
using SovereignWorkshopServer.Interfaces.Gemini; // Updated using statement
using SovereignWorkshopServer.Utils.SharedUtils; // Updated using statement
using SovereignWorkshopServer.Utils; // Existing using statement for SingleClientFactory
using static SovereignWorkshopServer.WorkshopConstants; // Added using static

namespace SovereignWorkshopServer.Services.Gemini;

public sealed class SovereignGeminiClient : MEA.IChatClient, ITokenCountingChatClient
{
    private const string ProviderName = "Gemini";

    /// <summary>
    /// Gets the Gemini model that is used to communicate with.
    /// </summary>
    private GenerativeModel? _client;

    private readonly MEA.ChatClientMetadata? _metadata;
    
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
    //    _metadata = new(ProviderName, null, client.Model);
    //  }

    /// <summary>
    /// Creates an instance of the Gemini API client using Google AI Studio API key.
    /// Falls back to VertexAI (project/region) if apiKey is null/empty or client creation fails.
    /// </summary>
    /// <param name="apiKey">API key provided by Google AI Studio (may be null).</param>
    /// <param name="model">Model to use (optional).</param>
    public SovereignGeminiClient(string? apiKey = null, string? model = null)
    {
        var chosenModel = model ?? DefaultFlashModel;
        try
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                // Try GoogleAI with apiKey first.
                var genAi = new GoogleAI(apiKey);
                _client = genAi.GenerativeModel(chosenModel);
                _metadata = new(ProviderName, null, chosenModel);
                Console.WriteLine(
                    $"[DEBUG] SovereignGeminiClient created using GoogleAI apiKey. Model={chosenModel}");
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"[DEBUG] GoogleAI initialization failed: {e.Message}");
            _client = null;
            _metadata = null;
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
                        ? new VertexAI(projectId: GcpProjectId, region: GcpRegion, endpointId: null, apiVersion: null, httpClientFactory: customFactory)
                        : new VertexAI(projectId: GcpProjectId, region: GcpRegion);

                    _client = genAi.GenerativeModel(chosenModel);
                    _metadata = new(ProviderName, null, chosenModel);
                    Console.WriteLine(
                        $"[DEBUG] SovereignGeminiClient created using VertexAI fallback. Project={GcpProjectId}, Region={GcpRegion}, Model={chosenModel}");


                    // Start a periodic timer to refresh ADC token if we have a credential.
                    if (_googleCredential != null)
                    {
                        // Schedule the timer to call RefreshAdcToken periodically.
                        _tokenRefreshTimer = new Timer(
                            async void (_) =>
                            {
                                await RefreshAdcTokenAsync().ConfigureAwait(false);
                            },
                            null,
                            _tokenRefreshInterval,
                            _tokenRefreshInterval);
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[DEBUG] VertexAI fallback failed: {e.Message}");
                    _client = null;
                    _metadata = null;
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

    /// <inheritdoc/>
    public async Task<MEA.ChatResponse> GetResponseAsync(
        IEnumerable<MEA.ChatMessage> messages,
        MEA.ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (messages == null) throw new ArgumentNullException(nameof(messages));

        var request = AbstractionMapper.ToGeminiGenerateContentRequest(this, messages, options);
        var requestOptions = AbstractionMapper.ToGeminiGenerateContentRequestOptions(options);

        // Inject safety settings / extra booleans from options.AdditionalProperties
        try
        {
            if (request != null && options?.AdditionalProperties is { } props)
            {
                // --- SAFETY SETTINGS: convert various shapes into List<SafetySetting> ---
                if (props.TryGetValue("GeminiSafetySettings", out var safetyObj) &&
                    safetyObj is IEnumerable safetyEnumerable)
                {
                    var safetyList = new List<SafetySetting>();
                    foreach (var item in safetyEnumerable)
                    {
                        var mapped = MapToSafetySetting(item);
                        if (mapped is { } mappedSetting)
                        {
                            safetyList.Add(mappedSetting);
                        }
                    }

                    if (safetyList.Count > 0)
                    {
                        request.SafetySettings = safetyList;
                    }
                }

                // --- OPTIONAL: Ensure GoogleSearch tool exists (defensive). AbstractionMapper often already set request.Tools from options.Tools. ---
                if (props.TryGetValue("EnsureGoogleSearchTool", out var ensureGs) &&
                    bool.TryParse(ensureGs?.ToString(), out var ensure) && ensure)
                {
                    // Make sure Tools instance exists
                    request.Tools ??= new Tools();

                    // If Tools implements IList<Tool> (unlikely but possible), try cast
                    if (request.Tools is IList listLike && request.Tools.GetType().IsGenericType &&
                        request.Tools.GetType().GetGenericArguments().FirstOrDefault() ==
                        typeof(Tool))
                    {
                        listLike.Add(new Tool
                            { GoogleSearch = new GoogleSearch() });
                    }
                    else
                    {
                        // Try to find a property on Tools that is a List<Tool> or ICollection<Tool> and add to it.
                        var toolsType = request.Tools.GetType();
                        var listProp = toolsType.GetProperties()
                            .FirstOrDefault(p => p.PropertyType.IsGenericType
                                                 && (p.PropertyType.GetGenericTypeDefinition() == typeof(List<>)
                                                     || p.PropertyType.GetInterfaces().Any(i =>
                                                         i == typeof(ICollection)))
                                                 && p.PropertyType.GetGenericArguments()[0] ==
                                                 typeof(Tool));
                        if (listProp != null)
                        {
                            var current = listProp.GetValue(request.Tools);
                            if (current == null)
                            {
                                var listInstance = Activator.CreateInstance(typeof(List<Tool>));
                                listProp.SetValue(request.Tools, listInstance);
                                current = listInstance;
                            }

                            if (current != null)
                            {
                                var addMethod = current.GetType().GetMethod("Add");
                                addMethod?.Invoke(current,
                                [
                                    new Tool
                                            { GoogleSearch = new GoogleSearch() }
                                ]);
                            }
                        }
                        else
                        {
                            // If Tools exposes a typed property for google search, set it directly
                            var gsProp = toolsType.GetProperty("GoogleSearch") ??
                                         toolsType.GetProperty("GoogleSearchRetrieval");
                            if (gsProp != null && gsProp.CanWrite)
                            {
                                if (gsProp.GetValue(request.Tools) == null)
                                {
                                    var gsInstance = Activator.CreateInstance(gsProp.PropertyType);
                                    gsProp.SetValue(request.Tools, gsInstance);
                                }
                            }
                            else
                            {
                                // Nothing we can do generically; log for developer inspection.
                                Console.WriteLine(
                                    "[DEBUG] Could not append GoogleSearch tool: Tools shape is unexpected.");
                            }
                        }
                    }
                }

                // --- OTHER FLAGS: example mapping for UseGrounding -> set GenerationConfig property if it exists ---
                if (props.TryGetValue("UseGrounding", out var groundingObj) &&
                    bool.TryParse(groundingObj?.ToString(), out var useGrounding) && useGrounding)
                {
                    request.GenerationConfig ??= new GenerationConfig();
                    var genConfType = request.GenerationConfig.GetType();
                    var groundingProp = genConfType.GetProperty("UseGrounding");
                    if (groundingProp != null && groundingProp.PropertyType == typeof(bool?))
                    {
                        groundingProp.SetValue(request.GenerationConfig, true);
                    }
                    else
                    {
                        // No typed property: consider adding a Tool or ToolConfig that represents grounding, or log.
                        Console.WriteLine("[DEBUG] GenerationConfig has no UseGrounding property; no-op.");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DEBUG] Failed to inject extra Gemini options: {ex.Message}");
        }


        if (_client == null) throw new InvalidOperationException();

        var response = await _client.GenerateContent(request, requestOptions, cancellationToken);
        return AbstractionMapper.ToChatResponse(response);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<MEA.ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<MEA.ChatMessage> messages,
        MEA.ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (messages == null) throw new ArgumentNullException(nameof(messages));

        var request = AbstractionMapper.ToGeminiGenerateContentRequest(this, messages, options);
        var requestOptions = AbstractionMapper.ToGeminiGenerateContentRequestOptions(options);

        if (_client == null) yield break;

        await foreach (var response in _client.GenerateContentStream(request, requestOptions, cancellationToken))
            yield return AbstractionMapper.ToChatResponseUpdate(response) ?? new MEA.ChatResponseUpdate();
    }

    /// <inheritdoc/>
    object? MEA.IChatClient.GetService(Type serviceType, object? serviceKey) =>
        serviceKey is not null ? null :
        serviceType == typeof(MEA.ChatClientMetadata) ? _metadata :
        serviceType == typeof(GenerativeModel) ? _client :
        serviceType?.IsInstanceOfType(this) is true ? this :
        null;

    // --- model-backed token counting helpers that build the same request used for generation ---
    public async Task<int> CountTokensForTextAsync(string text, MEA.ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        if (_client == null)
            throw new InvalidOperationException("GenerativeModel client is not available for token counting.");

        // Build a minimal ChatMessage to produce the same request shape used for generation.
        var chatMessages = new List<MEA.ChatMessage>
        {
            new(MEA.ChatRole.User, new List<MEA.AIContent> { new MEA.TextContent(text) })
        };

        // Use shared flow with messages method for cache key / request building.
        return await CountTokensForMessagesAsync(chatMessages, options, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountTokensForMessagesAsync(IEnumerable<MEA.ChatMessage>? messages,
        MEA.ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (messages == null) return 0;
        if (_client == null)
            throw new InvalidOperationException("GenerativeModel client is not available for token counting.");

        // Avoid multiple enumeration: materialize to list immediately.
        var messageList = messages as IList<MEA.ChatMessage> ?? messages.ToList();
        if (messageList.Count == 0) return 0;

        // ---------------------------------------------------------------------
        // Build deterministic cache key from options + messages (do NOT pass options
        // into the request we send to CountTokens - that injects generation fields).
        // ---------------------------------------------------------------------
        var conversationId = options?.ConversationId ?? string.Empty;
        var modelId = options?.ModelId ?? _metadata?.DefaultModelId ?? string.Empty;

        string requestSerialized;
        try
        {
            var sb = new StringBuilder();

            // Include key option fields that should scope the cache.
            if (!string.IsNullOrEmpty(modelId)) sb.Append("model=").Append(modelId).Append('|');
            if (!string.IsNullOrEmpty(conversationId)) sb.Append("conv=").Append(conversationId).Append('|');
            if (options?.Temperature is { } t) sb.Append("temp=").Append(t.ToString("G")).Append('|');
            if (options?.TopP is { } tp) sb.Append("topP=").Append(tp.ToString("G")).Append('|');
            if (options?.Seed is { } sd) sb.Append("seed=").Append(sd).Append('|');
            if (options?.MaxOutputTokens is { } mo) sb.Append("maxout=").Append(mo).Append('|');

            // Append each message in order: role + concatenated text parts.
            foreach (var cm in messageList)
            {
                var role = cm.Role.ToString();
                var textParts = cm.Contents.OfType<MEA.TextContent>().Select(tc => tc.Text ?? string.Empty);
                var text = string.Join("\n", textParts);
                sb.Append("msg[").Append(role).Append("]=").Append(text.Replace("\r\n", "\n")).Append("||");
            }

            requestSerialized = sb.ToString();
        }
        catch
        {
            // Fallback to concatenating message texts if something goes wrong (should be rare).
            requestSerialized = string.Join("\n", messageList.Select(cm =>
                string.Join("\n", cm.Contents.OfType<MEA.TextContent>().Select(tc => tc.Text ?? string.Empty))
            ));
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(requestSerialized));
        var shaHex = Convert.ToHexString(hash);

        var cacheKey = $"{modelId}:{conversationId}:{shaHex}";

        if (_tokenCountCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        // ---------------------------------------------------------------------
        // Build the request WITHOUT options so the generated payload is messaging-only
        // (CountTokens endpoint doesn't accept generationConfig/tooling fields).
        // ---------------------------------------------------------------------
        var request = AbstractionMapper.ToGeminiGenerateContentRequest(this, messageList, null);
        if (request == null)
            throw new InvalidOperationException("Failed to build generate-content request for token counting.");

        // Call model CountTokens and cache the result; propagate exceptions (no heuristic fallback).
        var tokenResult = await _client.CountTokens(request, null, cancellationToken).ConfigureAwait(false);
        if (tokenResult == null) throw new InvalidOperationException("CountTokens returned null token result.");

        var total = tokenResult.TotalTokens;
        _tokenCountCache.TryAdd(cacheKey, total);
        return total;
    }

    // expose a method to clear cache for this instance (not required, but useful).
    public void ClearTokenCountCache() => _tokenCountCache.Clear();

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
        catch { /* ignore */ }

        if (_client is not IDisposable disp) return;
        try { disp.Dispose(); } catch { /* ignore */ }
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
                    var token = await tokenAccess.GetAccessTokenForRequestAsync(null, CancellationToken.None).ConfigureAwait(false);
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
