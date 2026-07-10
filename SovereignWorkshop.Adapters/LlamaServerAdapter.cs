using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Adapters
{
    /// <summary>
    /// Adapter for llama-server HTTP API (non-streaming /v1/chat/completions usage).
    /// Maps ModelSettings.Prompt into the server request body (snake_case) and requests format: "json"
    /// Optionally includes a "grammar" field for GBNF-style structured output when provided in PromptSettings.Grammar.
    /// Returns the server response content (attempts JSON extraction and fence-stripping).
    /// </summary>
    public class LlamaServerAdapter : ILLMClient, ISlotStateManager
    {
        private readonly IHttpClientFactory _httpFactory;
        private readonly ILogger<LlamaServerAdapter> _logger;
        private readonly IConfiguration _config;

        private readonly string _clientName;

        enum ParseState { Normal, InThinking, InToolCall }

        // Restrict the capture group to valid Base64 characters, padding (=), and whitespace/newlines
        private static readonly Regex ImageMarkerRegex =
            new(@"\[image:(?<base64>[a-zA-Z0-9+\/=\s\r\n]+)\]", RegexOptions.Compiled);

        public LlamaServerAdapter(IHttpClientFactory? httpFactory, ILogger<LlamaServerAdapter>? logger,
            IConfiguration? config, string clientName = "LlamaServer.Local")
        {
            _httpFactory = httpFactory ?? throw new ArgumentNullException(nameof(httpFactory));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _clientName = clientName;
        }

        private HttpClient Client => _httpFactory.CreateClient(_clientName);

        public IReadOnlyDictionary<string, string> Attributes =>
            new Dictionary<string, string> { { "Provider", "llama-server" } };

        public async Task<LLMResponse> GetResponseAsync(LLMRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            var body = await BuildRequestBodyAsync(request, cancellationToken).ConfigureAwait(false);

            // Remove nulls to keep payload clean
            var pruned = body.Where(kv => kv.Value != null)
                .ToDictionary(kv => kv.Key, kv => kv.Value!);

            try
            {
                var raw = await ExecuteHttpCallAsync(pruned, cancellationToken).ConfigureAwait(false);
                if (raw == null)
                {
                    return new LLMResponse { Content = string.Empty };
                }

                return ParseAndNormalizeResponse(raw);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "LlamaServerAdapter: Exception while sending request to llama-server (will rethrow). BaseAddress={Base}",
                    Client.BaseAddress);
                throw;
            }
        }

        public async Task<StreamingResponse> StreamWithToolExtractionAsync(
            LLMRequest request,
            Action<string> onToken,
            Action<string> onThinkingToken,
            CancellationToken ct = default)
        {
            var client = _httpFactory.CreateClient(_clientName);
            var endpoint = $"{client.BaseAddress?.ToString().TrimEnd('/')}/v1/chat/completions";

            request.ModelSettings ??= new ModelSettings { Prompt = new PromptSettings() };
            var p = request.ModelSettings.Prompt ?? new PromptSettings();

            var requestBody = new Dictionary<string, object?>
            {
                { "messages", MapMessages(request.History, p) },
                { "temperature", p.Temperature ?? 0.6f },
                { "top_p", p.TopP ?? 0.95f },
                { "top_k", p.TopK ?? 20 },
                { "presence_penalty", p.PresencePenalty ?? 1f },
                { "frequency_penalty", p.FrequencyPenalty ?? 1f },
                { "max_tokens", p.MaxTokens ?? -1 },
                { "stream", true },
                { "stop", p.Stop ?? Array.Empty<string>() },
                { "grammar", null },
                { "response_format", null }
            };

            var templateKwargs = BuildChatTemplateKwargs(p);
            if (templateKwargs.Count > 0)
                requestBody["chat_template_kwargs"] = templateKwargs;

            ApplyReasoningBudget(requestBody, p);

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(requestBody)
            };

            using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                _logger.LogError("Llama-server streaming tool extraction error: {Error}", errorContent);
                return new StreamingResponse();
            }

            await using var networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var streamReader = new StreamReader(networkStream, System.Text.Encoding.UTF8, true, 4096, true);

            // Accumulators
            var fullContentSb = new System.Text.StringBuilder();
            var displayContentSb = new System.Text.StringBuilder();
            var reasoningContentSb = new System.Text.StringBuilder();
            var toolCalls = new List<ToolCall>();
            var toolJsonSb = new System.Text.StringBuilder();
            bool stopRequested = false;

            var state = ParseState.Normal;

            // Markers — support both Unicode block characters and custom XML-style [] brackets
            var toolOpen2581 = new string(new[] { '\u2581', '{' });
            var toolOpen2591 = new string(new[] { '\u2591', '{' });
            var toolOpenXml = "<tool_call>";
            var toolClose2581 = new string(new[] { '}', '\u2581' });
            var toolClose2591 = new string(new[] { '}', '\u2591' });
            var toolCloseXml = "</tool_call>";
            var thinkOpen = new string(new[] { '<', 't', 'h', 'i', 'n', 'k', '>' });
            var thinkClose = new string(new[] { '<', '/', 't', 'h', 'i', 'n', 'k', '>' });

            var partialBuffer = new System.Text.StringBuilder();

            while (!streamReader.EndOfStream)
            {
                ct.ThrowIfCancellationRequested();
                var line = await streamReader.ReadLineAsync(ct).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.StartsWith("data: [DONE]", StringComparison.OrdinalIgnoreCase))
                {
                    stopRequested = true;
                    break;
                }

                if (!line.StartsWith("data: ", StringComparison.OrdinalIgnoreCase)) continue;

                var jsonPayload = line.Substring(6).Trim();
                string? token = null;

                try
                {
                    using var jsonDocument = JsonDocument.Parse(jsonPayload);
                    var rootElement = jsonDocument.RootElement;

                    if (rootElement.TryGetProperty("choices", out var choicesArray) &&
                        choicesArray.ValueKind == JsonValueKind.Array &&
                        choicesArray.GetArrayLength() > 0)
                    {
                        var deltaElement = choicesArray[0].GetProperty("delta");

                        if (deltaElement.TryGetProperty("content", out var contentProperty) &&
                            contentProperty.ValueKind == JsonValueKind.String)
                        {
                            token = contentProperty.GetString();
                        }

                        // Check finish_reason for stop
                        if (deltaElement.TryGetProperty("finish_reason", out var finishReason) &&
                            finishReason.ValueKind == JsonValueKind.String)
                        {
                            var reason = finishReason.GetString();
                            if (reason == "stop" || reason == "tool_calls")
                                stopRequested = true;
                        }
                    }
                }
                catch (JsonException)
                {
                    _logger.LogWarning("Failed parsing SSE token frame: {Line}", line);
                    continue;
                }

                if (string.IsNullOrEmpty(token)) continue;

                fullContentSb.Append(token);
                partialBuffer.Append(token);

                // Process the partial buffer for markers
                var buf = partialBuffer.ToString();
                var processed = 0;

                while (processed < buf.Length)
                {
                    var remaining = buf.Substring(processed);

                    if (state == ParseState.InToolCall)
                    {
                        var closeIdx2581 = remaining.IndexOf(toolClose2581, StringComparison.Ordinal);
                        var closeIdx2591 = remaining.IndexOf(toolClose2591, StringComparison.Ordinal);
                        var closeIdxXml = remaining.IndexOf(toolCloseXml, StringComparison.Ordinal);
                        int closeIdx = -1;
                        int closeLen = 2;
                        var candidates = new (int idx, int len)[]
                        {
                            (closeIdx2581, 2),
                            (closeIdx2591, 2),
                            (closeIdxXml, toolCloseXml.Length)
                        }.Where(c => c.idx >= 0).OrderBy(c => c.idx).ToArray();
                        if (candidates.Length > 0)
                        {
                            closeIdx = candidates[0].idx;
                            closeLen = candidates[0].len;
                        }
                        if (closeIdx >= 0)
                        {
                            toolJsonSb.Append(remaining.Substring(0, closeIdx));
                            var jsonStr = CleanToolCallArguments(toolJsonSb.ToString().Trim());

                            // Parse the tool call JSON
                            try
                            {
                                using var doc = JsonDocument.Parse(jsonStr);
                                var root = doc.RootElement;

                                // Unwrap nested tool_calls array if present
                                if (root.TryGetProperty("tool_calls", out var toolCallsArr) &&
                                    toolCallsArr.ValueKind == JsonValueKind.Array &&
                                    toolCallsArr.GetArrayLength() > 0)
                                {
                                    root = toolCallsArr[0];
                                }

                                string? name = null;
                                string? args = "{}";
                                _logger.LogDebug("LlamaServerAdapter: detected tool call marker, JSON length={Len}", jsonStr.Length);

                                if (root.TryGetProperty("name", out var nameElem))
                                    name = nameElem.GetString();
                                if (root.TryGetProperty("arguments", out var argsElem))
                                {
                                    args = argsElem.ValueKind == JsonValueKind.String
                                        ? argsElem.GetString() ?? "{}"
                                        : argsElem.GetRawText();
                                }

                                if (!string.IsNullOrEmpty(name))
                                {
                                    toolCalls.Add(new ToolCall(
                                        $"call_{Guid.NewGuid():N}",
                                        name,
                                        args ?? "{}"));
                                }
                            }
                            catch (JsonException ex)
                            {
                                _logger.LogWarning(ex, "Failed to parse tool call JSON: {Json}", toolJsonSb.ToString());
                                // Add as malformed — LLM will retry with error
                                toolCalls.Add(new ToolCall(
                                    $"call_{Guid.NewGuid():N}",
                                    "unknown",
                                    "{}"));
                            }

                            toolJsonSb.Clear();
                            processed += closeIdx + closeLen;
                            state = ParseState.Normal;
                            continue;
                        }

                        // No close found — keep buffering
                        break;
                    }

                    // In Normal or InThinking state — look for open markers
                    int nextMarker = buf.Length - processed;
                    string? foundMarker = null;
                    int openMarkerLen = 2;

                    // Check for tool open (Unicode block + XML-style [] variants)
                    var toolIdx2581 = remaining.IndexOf(toolOpen2581, StringComparison.Ordinal);
                    var toolIdx2591 = remaining.IndexOf(toolOpen2591, StringComparison.Ordinal);
                    var toolIdxXml = remaining.IndexOf(toolOpenXml, StringComparison.Ordinal);
                    var openCandidates = new (int idx, int len)[]
                    {
                        (toolIdx2581, 2),
                        (toolIdx2591, 2),
                        (toolIdxXml, toolOpenXml.Length)
                    }.Where(c => c.idx >= 0).OrderBy(c => c.idx).ToArray();
                    if (openCandidates.Length > 0)
                    {
                        nextMarker = openCandidates[0].idx;
                        foundMarker = "tool";
                        openMarkerLen = openCandidates[0].len;
                    }

                    // Check for thinking open (only in Normal state)
                    if (state == ParseState.Normal)
                    {
                        var thinkIdx = remaining.IndexOf(thinkOpen, StringComparison.Ordinal);
                        if (thinkIdx >= 0 && (foundMarker == null || thinkIdx < nextMarker))
                        {
                            nextMarker = thinkIdx;
                            foundMarker = "think";
                            openMarkerLen = thinkOpen.Length;
                        }
                    }

                    // Check for thinking close (only in InThinking state)
                    if (state == ParseState.InThinking)
                    {
                        var thinkCloseIdx = remaining.IndexOf(thinkClose, StringComparison.Ordinal);
                        if (thinkCloseIdx >= 0 && (foundMarker == null || thinkCloseIdx < nextMarker))
                        {
                            nextMarker = thinkCloseIdx;
                            foundMarker = "thinkclose";
                            openMarkerLen = thinkClose.Length;
                        }
                    }

                    if (foundMarker == null)
                    {
                        // No more markers in this buffer — route remainder and advance processed pointer
                        RouteRemaining(remaining, state, displayContentSb, reasoningContentSb, onToken, onThinkingToken);
                        processed += remaining.Length;
                        break;
                    }

                    // Content before the marker
                    if (nextMarker > 0)
                    {
                        var beforeMarker = remaining.Substring(0, nextMarker);
                        RouteText(beforeMarker, state, displayContentSb, reasoningContentSb, onToken, onThinkingToken);
                    }

                    processed += nextMarker;

                    // Advance past the marker
                    if (foundMarker == "tool")
                    {
                        processed += openMarkerLen;
                        state = ParseState.InToolCall;
                        toolJsonSb.Clear();
                    }
                    else if (foundMarker == "think")
                    {
                        processed += openMarkerLen;
                        state = ParseState.InThinking;
                    }
                    else if (foundMarker == "thinkclose")
                    {
                        processed += openMarkerLen;
                        state = ParseState.Normal;
                    }
                }

                // Keep unprocessed buffer for cross-token markers
                if (processed < buf.Length)
                {
                    partialBuffer.Clear();
                    partialBuffer.Append(buf.Substring(processed));
                }
                else
                {
                    partialBuffer.Clear();
                }
            }

            // Flush any remaining partial buffer content
            var remainingBuf = partialBuffer.ToString();
            if (!string.IsNullOrEmpty(remainingBuf))
            {
                RouteText(remainingBuf, state == ParseState.InToolCall ? ParseState.Normal : state,
                    displayContentSb, reasoningContentSb, onToken, onThinkingToken);
            }

            return new StreamingResponse(
                FullContent: fullContentSb.ToString(),
                DisplayContent: displayContentSb.ToString().Trim(),
                ReasoningContent: reasoningContentSb.ToString().Trim(),
                ToolCalls: toolCalls,
                StopRequested: stopRequested);
        }

        private static void RouteText(string text, ParseState state,
            System.Text.StringBuilder displaySb, System.Text.StringBuilder reasoningSb,
            Action<string> onToken, Action<string> onThinkingToken)
        {
            if (state == ParseState.InThinking)
            {
                reasoningSb.Append(text);
                onThinkingToken(text);
            }
            else
            {
                displaySb.Append(text);
                onToken(text);
            }
        }

        private static void RouteRemaining(string text, ParseState state,
            System.Text.StringBuilder displaySb, System.Text.StringBuilder reasoningSb,
            Action<string> onToken, Action<string> onThinkingToken)
        {
            RouteText(text, state, displaySb, reasoningSb, onToken, onThinkingToken);
        }

        public async IAsyncEnumerable<string> StreamChatAsync(LLMRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var client = _httpFactory.CreateClient(_clientName);
            var endpoint = $"{client.BaseAddress?.ToString().TrimEnd('/')}/v1/chat/completions";

            // Establish settings overrides
            request.ModelSettings ??= new ModelSettings { Prompt = new PromptSettings() };
            request.ModelSettings = request.ModelSettings with
            {
                Prompt = (request.ModelSettings.Prompt ?? new PromptSettings()) with { Stream = true }
            };

            var p = request.ModelSettings?.Prompt;
            var responseFormat = p?.ResponseFormat?.ToLowerInvariant() == "json"
                ? new { type = "json_object" }
                : null;

            var requestBody = new Dictionary<string, object?>();

            requestBody["messages"] = MapMessages(request.History, p);

            requestBody["temperature"] = p?.Temperature ?? 0.6;
            requestBody["top_p"] = p?.TopP ?? 0.95;
            requestBody["top_k"] = p?.TopK ?? 20;
            requestBody["presence_penalty"] = p?.PresencePenalty ?? 1f;
            requestBody["frequency_penalty"] = p?.FrequencyPenalty ?? 1f;
            requestBody["max_tokens"] = p?.MaxTokens ?? -1;
            requestBody["stream"] = true;
            requestBody["stop"] = p?.Stop ?? Array.Empty<string>();
            requestBody["grammar"] = !string.IsNullOrWhiteSpace(p?.Grammar) ? p.Grammar : null;
            requestBody["response_format"] = responseFormat;

            // Map and add chat template parameters
            var templateKwargs = BuildChatTemplateKwargs(p);
            if (templateKwargs.Count > 0)
            {
                requestBody["chat_template_kwargs"] = templateKwargs;
            }

            // Map and enforce sampler budget
            ApplyReasoningBudget(requestBody, p);

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(requestBody)
            };

            using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                _logger.LogError("Llama-server streaming interface error body: {Error}", errorContent);
                yield break;
            }

            await using var networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var streamReader = new StreamReader(networkStream, System.Text.Encoding.UTF8, true, 4096, true);

            while (!streamReader.EndOfStream)
            {
                ct.ThrowIfCancellationRequested();
                var line = await streamReader.ReadLineAsync(ct).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.StartsWith("data: [DONE]", StringComparison.OrdinalIgnoreCase)) break;

                if (line.StartsWith("data: ", StringComparison.OrdinalIgnoreCase))
                {
                    var jsonPayload = line.Substring(6).Trim();
                    string? targetContentToken = null;

                    try
                    {
                        using var jsonDocument = JsonDocument.Parse(jsonPayload);
                        var rootElement = jsonDocument.RootElement;

                        if (rootElement.TryGetProperty("choices", out var choicesArray) &&
                            choicesArray.ValueKind == JsonValueKind.Array &&
                            choicesArray.GetArrayLength() > 0)
                        {
                            var deltaElement = choicesArray[0].GetProperty("delta");

                            if (deltaElement.TryGetProperty("content", out var contentProperty) &&
                                contentProperty.ValueKind == JsonValueKind.String)
                            {
                                targetContentToken = contentProperty.GetString();
                            }
                        }
                    }
                    catch (JsonException)
                    {
                        _logger.LogWarning("Failed parsing target data token frame line payload: {Line}", line);
                    }

                    if (!string.IsNullOrEmpty(targetContentToken))
                    {
                        yield return targetContentToken;
                    }
                }
            }
        }

        #region Private Helpers

        private async Task<Dictionary<string, object?>> BuildRequestBodyAsync(LLMRequest request,
            CancellationToken cancellationToken)
        {
            var p = request.ModelSettings?.Prompt;
            var body = new Dictionary<string, object?>();

            body["messages"] = MapMessages(request.History, p);

            // Model selection
            body["model"] = p?.Metadata != null && p.Metadata.TryGetValue("model", out var md)
                ? md
                : _config["LlamaServer:Local:ChatModel"];

            // Map template parameters
            var templateKwargs = BuildChatTemplateKwargs(p);
            if (templateKwargs.Count > 0)
            {
                body["chat_template_kwargs"] = templateKwargs;
            }

            // Map and enforce sampler budget
            ApplyReasoningBudget(body, p);

            // Map reasoning_format
            if (p?.Metadata != null && p.Metadata.TryGetValue("reasoning_format", out var format))
            {
                body["reasoning_format"] = format;
            }
            else
            {
                // "deepseek" template matches Qwen's thinking tag format and causes llama-server
                // to split reasoning into a separate `reasoning_content` field in the response.
                body["reasoning_format"] = "deepseek";
            }

            if (!string.IsNullOrWhiteSpace(p?.ReasoningEffort))
            {
                body["reasoning_effort"] = p!.ReasoningEffort;
            }
            else if (p?.Thinking != null)
            {
                body["reasoning_effort"] = p!.Thinking.Value ? "high" : "low";
            }

            // Standard generation parameters
            body["temperature"] = p?.Temperature;
            body["top_p"] = p?.TopP;
            body["top_k"] = p?.TopK;
            body["frequency_penalty"] = p?.FrequencyPenalty;
            body["presence_penalty"] = p?.PresencePenalty;
            body["thinking"] = p?.Thinking;
            body["max_tokens"] = p?.NumPredict ?? p?.MaxTokens;
            body["stream"] = false;
            body["seed"] = p?.Seed;
            body["stop"] = p?.Stop;
            body["cache_prompt"] = p?.CachePrompt ?? true;
            body["slot_id"] = p?.SlotId;

            // Include grammar if provided
            if (!string.IsNullOrWhiteSpace(p?.Grammar))
            {
                body["grammar"] = p!.Grammar;
            }
            else if (p?.Metadata != null && p.Metadata.TryGetValue("grammarPath", out var gp) &&
                     !string.IsNullOrWhiteSpace(gp))
            {
                try
                {
                    var text = await File.ReadAllTextAsync(gp, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(text)) body["grammar"] = text;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to read grammar from path {Path}", gp);
                }
            }

            return body;
        }

        private async Task<string?> ExecuteHttpCallAsync(Dictionary<string, object> payload,
            CancellationToken cancellationToken)
        {
            string endpoint = "/v1/chat/completions";
            var client = Client;
            _logger.LogDebug("LlamaServerAdapter: about to POST to endpoint={Endpoint} base={Base} keys={Keys}",
                endpoint, client.BaseAddress, string.Join(",", payload.Keys));
            var start = DateTime.UtcNow;

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(payload,
                    options: new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
            };
            var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var duration = DateTime.UtcNow - start;
            _logger.LogDebug("LlamaServerAdapter: request took {Ms} ms (status={Status})",
                (int)duration.TotalMilliseconds, resp.StatusCode);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("LlamaServerAdapter: non-success {Status} from server", resp.StatusCode);
                var rawErr = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogDebug("LlamaServerAdapter: non-success body preview: {Preview}",
                    rawErr?.Length > 500 ? rawErr.Substring(0, 500) + "..." : rawErr);
                return null;
            }

            var raw = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                var preview = raw?.Length > 200 ? raw.Substring(0, 200) + "..." : raw;
                _logger.LogDebug(
                    "LlamaServerAdapter: raw response status={Status}, length={Len}, preview={Preview}",
                    resp.StatusCode, raw?.Length ?? 0, preview);
            }
            catch (Exception logEx)
            {
                _logger.LogDebug(logEx, "LlamaServerAdapter: failed to log raw response preview");
            }

            return raw;
        }

        private LLMResponse ParseAndNormalizeResponse(string raw)
        {
            var cleaned = StripMarkdownFences(raw);
            var trimmed = cleaned?.Trim() ?? string.Empty;
            if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
            {
                try
                {
                    trimmed = JsonSerializer.Deserialize<string>(trimmed) ?? string.Empty;
                }
                catch
                {
                    // ignore - leave trimmed as-is
                }
            }

            trimmed = Regex.Replace(trimmed, @"(\r?\n){3,}", "\n\n");
            cleaned = trimmed;

            if (string.IsNullOrWhiteSpace(cleaned))
            {
                try
                {
                    var rawPreview = raw?.Length > 500 ? raw.Substring(0, 500) + "..." : raw;
                    _logger.LogWarning(
                        "LlamaServerAdapter: cleaned response is empty after stripping/trim. Returning raw body as fallback. rawLen={LenRaw}, cleanedLen={LenClean}, rawPreview={Preview}",
                        raw?.Length ?? 0, cleaned?.Length ?? 0, rawPreview);
                }
                catch (Exception logEx)
                {
                    _logger.LogDebug(logEx, "LlamaServerAdapter: failed to log raw/cleaned fallback preview");
                }

                return new LLMResponse { Content = raw?.Trim() ?? string.Empty };
            }

            try
            {
                using var doc = JsonDocument.Parse(cleaned);

                var meta = new Dictionary<string, string?>();
                JsonElement choicesElem = default;
                try
                {
                    if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                        choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                    {
                        choicesElem = choices;
                        var firstForMeta = choices[0];
                        if (firstForMeta.ValueKind == JsonValueKind.Object &&
                            firstForMeta.TryGetProperty("finish_reason", out var finishReasonElem) &&
                            finishReasonElem.ValueKind == JsonValueKind.String)
                        {
                            meta["finish_reason"] = finishReasonElem.GetString();
                        }
                    }

                    if (doc.RootElement.TryGetProperty("usage", out var usage) &&
                        usage.ValueKind == JsonValueKind.Object)
                    {
                        if (usage.TryGetProperty("completion_tokens", out var ct) &&
                            ct.ValueKind == JsonValueKind.Number)
                            meta["usage_completion_tokens"] = ct.GetRawText();
                        if (usage.TryGetProperty("prompt_tokens", out var pt) &&
                            pt.ValueKind == JsonValueKind.Number)
                            meta["usage_prompt_tokens"] = pt.GetRawText();
                        if (usage.TryGetProperty("total_tokens", out var tt) &&
                            tt.ValueKind == JsonValueKind.Number)
                            meta["usage_total_tokens"] = tt.GetRawText();
                    }
                }
                catch
                {
                    // non-fatal
                }

                if (choicesElem.ValueKind == JsonValueKind.Array && choicesElem.GetArrayLength() > 0)
                {
                    var firstChoice = choicesElem[0];
                    if (firstChoice.TryGetProperty("message", out var message) &&
                        message.ValueKind == JsonValueKind.Object)
                    {
                        string? contentExtracted = null;
                        string? reasoningExtracted = null;

                        if (message.TryGetProperty("content", out var contentElem))
                        {
                            contentExtracted = ExtractContentFromJsonElement(contentElem);
                        }

                        if (message.TryGetProperty("reasoning_content", out var reasoningElem))
                        {
                            reasoningExtracted = ExtractContentFromJsonElement(reasoningElem);
                        }

                        // Defense-in-depth: strip any inline thinking tags that may have
                        // leaked into content when llama-server didn't properly separate fields.
                        if (!string.IsNullOrWhiteSpace(contentExtracted))
                        {
                            var split = SplitThinkingTags(StripMarkdownFences(contentExtracted));
                            contentExtracted = split.Content;
                            if (!string.IsNullOrWhiteSpace(split.Reasoning) &&
                                string.IsNullOrWhiteSpace(reasoningExtracted))
                            {
                                reasoningExtracted = split.Reasoning;
                            }
                        }

                        // Fallback: if content is empty, try reasoning_content as last resort.
                        if (string.IsNullOrWhiteSpace(contentExtracted) &&
                            !string.IsNullOrWhiteSpace(reasoningExtracted))
                        {
                            contentExtracted = StripMarkdownFences(reasoningExtracted);
                        }

                        if (!string.IsNullOrWhiteSpace(contentExtracted) ||
                            !string.IsNullOrWhiteSpace(reasoningExtracted))
                        {
                            return new LLMResponse
                            {
                                Content = contentExtracted ?? string.Empty,
                                ReasoningContent = reasoningExtracted ?? string.Empty,
                                Metadata = meta.Where(kv => kv.Value != null)
                                    .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                            };
                        }
                    }

                    if (firstChoice.TryGetProperty("delta", out var delta) &&
                        delta.ValueKind == JsonValueKind.Object &&
                        delta.TryGetProperty("content", out var deltaContent))
                    {
                        if (deltaContent.ValueKind == JsonValueKind.String)
                            return new LLMResponse
                            {
                                Content = deltaContent.GetString() ?? cleaned,
                                Metadata = meta.Where(kv => kv.Value != null)
                                    .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                            };
                    }

                    if (firstChoice.TryGetProperty("text", out var textFallback) &&
                        textFallback.ValueKind == JsonValueKind.String)
                    {
                        return new LLMResponse
                        {
                            Content = textFallback.GetString() ?? cleaned,
                            Metadata = meta.Where(kv => kv.Value != null)
                                .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                        };
                    }
                }

                return new LLMResponse { Content = cleaned };
            }
            catch (JsonException)
            {
                return new LLMResponse { Content = cleaned };
            }
        }

        private List<Dictionary<string, object?>> MapMessages(IEnumerable<LLMMessage> history, PromptSettings? p)
        {
            var messages = new List<Dictionary<string, object?>>();
            foreach (var m in history)
            {
                var role = NormalizeRole(m.Role);
                var dict = new Dictionary<string, object?>
                {
                    { "role", role },
                    {
                        "content", string.Equals(role, "user", StringComparison.OrdinalIgnoreCase)
                            ? ProcessMessageContentWithImages(m.Content)
                            : m.Content
                    }
                };

                messages.Add(dict);
            }

            // Inject think token safely only on the outgoing mapped DTO payload
            if (p?.Metadata != null && p.Metadata.TryGetValue("requires_think_token", out var reqFlag) &&
                reqFlag == "true" && p.Thinking.HasValue)
            {
                var token = p.Thinking.Value ? "/think" : "/no_think";
                if (messages.Count > 0 && string.Equals(messages[0]["role"]?.ToString(), "system",
                        StringComparison.OrdinalIgnoreCase))
                {
                    var currentContent = messages[0]["content"]?.ToString() ?? string.Empty;
                    messages[0]["content"] = token + "\n" + currentContent;
                }
                else
                {
                    messages.Insert(0, new Dictionary<string, object?>
                    {
                        { "role", "system" },
                        { "content", token }
                    });
                }
            }

            return messages;
        }

        // error, diagnostics, notification roles are only meant to be for UI display purposes, not for model consumption.
        private static string NormalizeRole(string? rawRole)
        {
            var role = (rawRole ?? "user").ToLowerInvariant();
            return role switch
            {
                "developer" or "system" => "system",
                "assistant" or "model" => "assistant",
                "tool" => "tool",
                "error" or "diagnostics" or "notification" => "system",
                _ => "user"
            };
        }

        private static Dictionary<string, object?> BuildChatTemplateKwargs(PromptSettings? p)
        {
            var templateKwargs = new Dictionary<string, object?>();
            if (p?.Thinking != null)
            {
                templateKwargs["enable_thinking"] = p.Thinking.Value;

                bool preserveThinking = true;
                if (p.Metadata != null && p.Metadata.TryGetValue("preserve_thinking", out var ptFlag))
                {
                    preserveThinking = string.Equals(ptFlag, "true", StringComparison.OrdinalIgnoreCase);
                }

                templateKwargs["preserve_thinking"] = p.Thinking.Value && preserveThinking;
            }

            return templateKwargs;
        }

        private static void ApplyReasoningBudget(Dictionary<string, object?> body, PromptSettings? p)
        {
            if (p?.Thinking == false)
            {
                // Forces sampler shutdown for standard completion behaviors
                body["reasoning_budget_tokens"] = 0;
                body["thinking_budget_tokens"] = 0;
            }
            else if (p?.ReasoningBudgetTokens != null)
            {
                body["reasoning_budget_tokens"] = p.ReasoningBudgetTokens.Value;
                body["thinking_budget_tokens"] = p.ReasoningBudgetTokens.Value;
            }
            else if (p?.Metadata != null)
            {
                if (p.Metadata.TryGetValue("reasoning_budget_tokens", out var budgetStr) &&
                    int.TryParse(budgetStr, out var budget))
                {
                    body["reasoning_budget_tokens"] = budget;
                }
                else if (p.Metadata.TryGetValue("thinking_budget_tokens", out var thinkBudgetStr) &&
                         int.TryParse(thinkBudgetStr, out var thinkBudget))
                {
                    body["thinking_budget_tokens"] = thinkBudget;
                }
            }
        }

        private static object ProcessMessageContentWithImages(object? content)
        {
            if (content == null) return string.Empty;

            if (content is string contentStr)
            {
                var imageMatch = ImageMarkerRegex.Match(contentStr);
                if (imageMatch.Success)
                {
                    var base64Image = imageMatch.Groups["base64"].Value.Trim();

                    // Defense: Real base64 images are always much larger than 150 characters.
                    // This prevents code blocks, regex definitions, and textual examples from being treated as images.
                    if (base64Image.Length > 150)
                    {
                        var textContent = ImageMarkerRegex.Replace(contentStr, "").Trim();

                        return new List<object>
                        {
                            new { type = "text", text = textContent },
                            new
                            {
                                type = "image_url", image_url = new { url = $"data:image/jpeg;base64,{base64Image}" }
                            }
                        };
                    }
                }

                return contentStr;
            }

            return content;
        }

        public Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage>? messages, string? conversationId,
            CancellationToken cancellationToken = default)
        {
            if (messages == null) return Task.FromResult(0);
            var totalChars = messages.SelectMany(m => m.Contents).Sum(p => p.Text?.Length ?? 0);
            var estimated = (int)Math.Ceiling(totalChars / 4.0);
            return Task.FromResult(estimated);
        }

        private static string StripMarkdownFences(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return s ?? string.Empty;
            var trimmed = s.Trim();
            if ((trimmed.StartsWith("```json") || trimmed.StartsWith("```")) && trimmed.Contains("```"))
            {
                var firstNewline = trimmed.IndexOf('\n');
                if (firstNewline >= 0)
                {
                    var withoutOpen = trimmed.Substring(firstNewline + 1);
                    var closingFence = withoutOpen.LastIndexOf("```");
                    if (closingFence >= 0)
                    {
                        return withoutOpen.Substring(0, closingFence).Trim();
                    }

                    return withoutOpen.Trim();
                }
            }

            return trimmed;
        }

        /// <summary>
        /// Splits text containing inline thinking tags (Qwen: <think>...</think>) into clean content and reasoning.
        /// Returns (Content outside tags, Reasoning inside tags).
        /// </summary>
        private static (string Content, string Reasoning) SplitThinkingTags(string s)
        {
            var openTag = new string(new[] { '<', 't', 'h', 'i', 'n', 'k', '>' });
            var closeTag = new string(new[] { '<', '/', 't', 'h', 'i', 'n', 'k', '>' });

            var reasoningSb = new System.Text.StringBuilder();
            var contentSb = new System.Text.StringBuilder();
            var idx = 0;

            while (idx < s.Length)
            {
                var nextOpen = s.IndexOf(openTag, idx, StringComparison.Ordinal);
                if (nextOpen < 0)
                {
                    contentSb.Append(s.Substring(idx));
                    break;
                }

                // Append content before the tag
                if (nextOpen > idx)
                {
                    contentSb.Append(s.Substring(idx, nextOpen - idx));
                }

                var afterOpen = nextOpen + openTag.Length;
                var nextClose = s.IndexOf(closeTag, afterOpen, StringComparison.Ordinal);
                if (nextClose < 0)
                {
                    // FIX: Treat remainder after the open tag as content to strip the <think> tag
                    contentSb.Append(s.Substring(afterOpen));
                    break;
                }

                // Append reasoning between tags
                reasoningSb.Append(s.Substring(afterOpen, nextClose - afterOpen));

                idx = nextClose + closeTag.Length;
            }

            var content = contentSb.ToString().Trim();
            var reasoning = reasoningSb.ToString().Trim();

            // Collapse excessive whitespace in content
            content = Regex.Replace(content, @"(\r?\n){3,}", "\n\n").Trim();

            return (content, reasoning);
        }

        /// <summary>
        /// Strips thinking tags and XML-like tags from tool call arguments, returning clean JSON.
        /// Falls back to "{}" if the arguments are structurally broken and unrecoverable.
        /// </summary>
        private static string CleanToolCallArguments(string argsJson)
        {
            if (string.IsNullOrWhiteSpace(argsJson))
                return "{}";

            // 1. Strip leaked escaped quotes at end of JSON string values.
            //    The LLM sometimes embeds \" + whitespace before the real closing quote,
            //    producing values like "*.cs\" " → literal string *.cs" .
            //    A legitimate escaped quote has content after it, not just whitespace + closing ".
            var cleaned = Regex.Replace(argsJson, "\\\"(\\s*)\"(?=[,}])", "\"", RegexOptions.None);
            if (cleaned != argsJson)
            {
                try
                {
                    using var doc = JsonDocument.Parse(cleaned);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        return cleaned;
                }
                catch { }
            }

            // 2. Try parsing as-is — if already valid JSON object, return it
            try
            {
                using var doc = JsonDocument.Parse(argsJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    return argsJson;
            }
            catch { }

            // 3. Strip thinking tags and XML-like function call syntax, then retry
            var stripped = StripThinkingFromArguments(argsJson);
            if (stripped != argsJson)
            {
                try
                {
                    using var doc = JsonDocument.Parse(stripped);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        return stripped;
                }
                catch { }
            }

            // 4. Structurally broken (e.g., thinking injected mid-value) — fall back to empty
            return "{}";
        }

        /// <summary>
        /// Removes thinking tags (...), XML-like tags (&lt;function&gt;, &lt;parameter&gt;, etc.),
        /// and collapses excess whitespace. Returns the original string if no tags found.
        /// </summary>
        private static string StripThinkingFromArguments(string s)
        {
            var openTag = new string(new[] { '<', 't', 'h', 'i', 'n', 'k', '>' });
            var closeTag = new string(new[] { '<', '/', 't', 'h', 'i', 'n', 'k', '>' });

            var result = s;
            bool changed = false;

            // Strip ... tags
            var idx = result.IndexOf(openTag, StringComparison.Ordinal);
            while (idx >= 0)
            {
                changed = true;
                var afterOpen = idx + openTag.Length;
                var nextClose = result.IndexOf(closeTag, afterOpen, StringComparison.Ordinal);
                if (nextClose >= 0)
                {
                    result = result.Substring(0, idx) + result.Substring(nextClose + closeTag.Length);
                    idx = result.IndexOf(openTag, idx, StringComparison.Ordinal);
                }
                else
                {
                    // Unclosed tag — strip from open tag to end
                    result = result.Substring(0, idx);
                    break;
                }
            }

            // Strip XML-like tags: &lt;function&gt;, &lt;/function&gt;, &lt;parameter...&gt;, etc.
            if (changed || Regex.IsMatch(result, @"<\??/?\w+[^>]*>"))
            {
                var xmlStripped = Regex.Replace(result, @"<\??/?\w+[^>]*>", string.Empty);
                if (xmlStripped != result)
                {
                    changed = true;
                    result = xmlStripped;
                }
            }

            if (!changed)
                return s;

            // Collapse excess whitespace
            result = Regex.Replace(result, @"\s+", " ").Trim();
            return result;
        }

        private static string ExtractContentFromJsonElement(JsonElement contentElem)
        {
            if (contentElem.ValueKind == JsonValueKind.String)
                return contentElem.GetString() ?? string.Empty;

            if (contentElem.ValueKind == JsonValueKind.Object)
            {
                if (contentElem.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                    return textProp.GetString() ?? string.Empty;

                if (contentElem.TryGetProperty("content", out var contentProp) &&
                    contentProp.ValueKind == JsonValueKind.String)
                    return contentProp.GetString() ?? string.Empty;

                if (contentElem.TryGetProperty("parts", out var partsProp) &&
                    partsProp.ValueKind == JsonValueKind.Array)
                {
                    var sbParts = new System.Text.StringBuilder();
                    foreach (var p in partsProp.EnumerateArray())
                    {
                        if (p.ValueKind == JsonValueKind.String)
                            sbParts.AppendLine(p.GetString() ?? string.Empty);
                        else if (p.ValueKind == JsonValueKind.Object)
                        {
                            if (p.TryGetProperty("text", out var pt) && pt.ValueKind == JsonValueKind.String)
                                sbParts.AppendLine(pt.GetString() ?? string.Empty);
                            else if (p.TryGetProperty("content", out var pc) && pc.ValueKind == JsonValueKind.String)
                                sbParts.AppendLine(pc.GetString() ?? string.Empty);
                            else
                                sbParts.AppendLine(p.GetRawText());
                        }
                        else
                        {
                            sbParts.AppendLine(p.GetRawText());
                        }
                    }

                    return sbParts.ToString().Trim();
                }

                return contentElem.GetRawText();
            }

            if (contentElem.ValueKind == JsonValueKind.Array)
            {
                var sb = new System.Text.StringBuilder();
                foreach (var part in contentElem.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.String)
                        sb.AppendLine(part.GetString() ?? string.Empty);
                    else if (part.ValueKind == JsonValueKind.Object)
                    {
                        if (part.TryGetProperty("text", out var pText) && pText.ValueKind == JsonValueKind.String)
                        {
                            sb.AppendLine(pText.GetString() ?? string.Empty);
                        }
                        else if (part.TryGetProperty("content", out var pContent) &&
                                 pContent.ValueKind == JsonValueKind.String)
                        {
                            sb.AppendLine(pContent.GetString() ?? string.Empty);
                        }
                        else
                        {
                            sb.AppendLine(part.GetRawText());
                        }
                    }
                    else
                    {
                        sb.AppendLine(part.GetRawText());
                    }
                }

                return sb.ToString().Trim();
            }

            return contentElem.GetRawText();
        }
        #endregion

        #region ISlotStateManager Methods

        public async Task SaveSlotStateAsync(int slotId, string snapshotFilename,
            CancellationToken cancellationToken = default)
        {
            var endpoint = $"/slots/{slotId}?action=save";
            var body = new { filename = snapshotFilename };

            _logger.LogDebug("SlotStateManager: saving slot {SlotId} state to {Filename}", slotId, snapshotFilename);

            using var response = await Client.PostAsJsonAsync(endpoint, body, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var errBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogError("SlotStateManager: save failed for slot {SlotId}: {Status} {Body}",
                    slotId, response.StatusCode, errBody);
                throw new InvalidOperationException($"Slot state save failed: {response.StatusCode} {errBody}");
            }

            _logger.LogInformation("SlotStateManager: slot {SlotId} state saved to {Filename}", slotId,
                snapshotFilename);
        }

        public async Task LoadSlotStateAsync(int slotId, string snapshotFilename,
            CancellationToken cancellationToken = default)
        {
            var endpoint = $"/slots/{slotId}?action=restore";
            var body = new { filename = snapshotFilename };

            _logger.LogDebug("SlotStateManager: restoring slot {SlotId} state from {Filename}", slotId,
                snapshotFilename);

            using var response = await Client.PostAsJsonAsync(endpoint, body, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var errBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogError("SlotStateManager: restore failed for slot {SlotId}: {Status} {Body}",
                    slotId, response.StatusCode, errBody);
                throw new InvalidOperationException($"Slot state restore failed: {response.StatusCode} {errBody}");
            }

            _logger.LogInformation("SlotStateManager: slot {SlotId} state restored from {Filename}", slotId,
                snapshotFilename);
        }

        public async Task ResetSlotAsync(int slotId, CancellationToken cancellationToken = default)
        {
            var endpoint = $"/slots/{slotId}?action=erase";

            _logger.LogDebug("SlotStateManager: erasing slot {SlotId} context", slotId);

            using var response = await Client.PostAsync(endpoint, null, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var errBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogError("SlotStateManager: erase failed for slot {SlotId}: {Status} {Body}",
                    slotId, response.StatusCode, errBody);
                throw new InvalidOperationException($"Slot erase failed: {response.StatusCode} {errBody}");
            }

            _logger.LogInformation("SlotStateManager: slot {SlotId} context erased", slotId);
        }

        #endregion
    }
}