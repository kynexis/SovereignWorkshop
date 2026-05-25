using System.Net.Http.Json;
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
    public class LlamaServerAdapter : ILLMClient
    {
        private readonly IHttpClientFactory _httpFactory;
        private readonly ILogger<LlamaServerAdapter> _logger;
        private readonly IConfiguration _config;
        private readonly string _clientName;
        private static readonly Regex ImageMarkerRegex = new(@"\[image:(?<base64>[^\]]+)\]", RegexOptions.Compiled);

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

            // Build a single prompt string: system + user/assistant lines
            var system =
                request.History.FirstOrDefault(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
                    ?.Content ?? string.Empty;
            var others = request.History
                .Where(m => !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
                .Select(m => $"{(m.Role ?? "user").ToUpperInvariant()}: {m.Content}");
            var prompt = (system + "\n\n" + string.Join("\n\n", others)).Trim();

            var p = request.ModelSettings?.Prompt;

            // Build request body with snake_case fields expected by llama-server
            var body = new Dictionary<string, object?>();

            // Prefer constructing a "messages" array for chat/completions endpoints.
            // Map canonical LLMRequest.History -> messages[{role, content}] to avoid sending the entire JSON as raw prompt.
            var messages = new List<Dictionary<string, object?>>();
            foreach (var m in request.History)
            {
                // Normalize roles: llama-server strictly expects "system", "user", "assistant"
                var role = (m.Role ?? "user").ToLowerInvariant();
                    
                // Map extended roles to standard LLM roles
                role = role switch
                {
                    "developer" or "system" => "system",
                    "assistant" or "model" => "assistant",
                    "error" or "diagnostics" or "notification" => "system", // Treat metadata roles as system context
                    _ => "user"
                };
                
                var content = m.Content ?? string.Empty;

                var imageMatch = ImageMarkerRegex.Match(content);

                object contentPayload;
                if (imageMatch.Success)
                {
                    var base64Image = imageMatch.Groups["base64"].Value;
                    var textContent = ImageMarkerRegex.Replace(content, "").Trim();

                    contentPayload = new List<object>
                    {
                        new { type = "text", text = textContent },
                        new { type = "image_url", image_url = new { url = $"data:image/jpeg;base64,{base64Image}" } }
                    };
                }
                else
                {
                    contentPayload = content;
                }

                messages.Add(new Dictionary<string, object?>
                {
                    { "role", role },
                    { "content", contentPayload }
                });
            }


            // Attach messages array
            body["messages"] = messages;

            // model selection (keep as before)
            body["model"] = p?.Metadata != null && p.Metadata.TryGetValue("model", out var md)
                ? md
                : _config["LlamaServer:Local:ChatModel"];

            // Map reasoning / thinking preferences into llama-server parameters.
            // Prefer an explicit ReasoningEffort string if provided; otherwise derive from Thinking boolean.
            if (!string.IsNullOrWhiteSpace(p?.ReasoningEffort))
            {
                body["reasoning_effort"] = p!.ReasoningEffort;
            }
            else if (p?.Thinking != null)
            {
                // simple mapping: true -> "high", false -> "low"
                body["reasoning_effort"] = p!.Thinking.Value ? "high" : "low";
            }

            // Provide chat_template_kwargs as a flexible place for model-specific flags.
            // Some llama-server variants / frontends accept chat_template_kwargs to configure thinking.
            var templateKwargs = new Dictionary<string, object?>();
            // Priority:
            // 1) If explicit Thinking flag provided by client, use it.
            // 2) Else if ReasoningEffort provided, include it (do not override thinking).
            if (p?.Thinking != null)
            {
                // Explicit client request to enable/disable thinking -> forward it.
                templateKwargs["thinking"] = p.Thinking.Value;
            }
            else if (!string.IsNullOrWhiteSpace(p?.ReasoningEffort))
            {
                // Client requested an explicit reasoning effort string (e.g. "high"/"low") -> forward it.
                templateKwargs["reasoning_effort"] = p!.ReasoningEffort;
            }
            // Do not inject a default thinking=false. If callers want to explicitly disable thinking,
            // they should set PromptSettings.Thinking = false so the intention is explicit.

            if (templateKwargs.Count > 0) body["chat_template_kwargs"] = templateKwargs;

            // Optional fallback: if a provider/model requires explicit prompt tokens, prepend to system message.
            // Use Metadata["requires_think_token"] = "true" on configuration to enable this behavior.
            if (p?.Metadata != null && p.Metadata.TryGetValue("requires_think_token", out var reqFlag) &&
                reqFlag == "true" && p.Thinking.HasValue)
            {
                var token = p.Thinking.Value ? "/think" : "/no_think";
                // Prepend to the first system message (if exists) or to a new system message at the beginning.
                if (request.History != null && request.History.Count > 0 && string.Equals(request.History[0].Role,
                        "system", StringComparison.OrdinalIgnoreCase))
                {
                    // mutate the first history item content (safe: LLMRequest usually built per-call)
                    request.History[0].Content = token + "\n" + request.History[0].Content;
                }
                else
                {
                    // insert a system token message at start
                    var tokenMsg = new LLMMessage { Role = "system", Content = token };
                    // Prepend the new message to the existing history list
                    request.History.Insert(0, tokenMsg);
                    // rebuild messages array to pick up changed history below (if necessary)
                }
            }

            // Standard generation params
            body["temperature"] = p?.Temperature;
            body["top_p"] = p?.TopP;
            body["top_k"] = p?.TopK;
            body["frequency_penalty"] = p?.FrequencyPenalty;
            body["presence_penalty"] = p?.PresencePenalty;
            body["thinking"] = p?.Thinking;
            body["reasoning_effort"] = p?.ReasoningEffort;
            body["max_tokens"] = p?.NumPredict ?? p?.MaxTokens;
            body["stream"] = p?.Stream;
            body["seed"] = p?.Seed;
            body["stop"] = p?.Stop;
            // Map CachePrompt/SlotId from PromptSettings if provided; otherwise omit defaults so payload stays compact.
            // cache_prompt defaults to false, slot_id defaults to 0 when caller doesn't set them.
            body["cache_prompt"] = p?.CachePrompt ?? false;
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
                    // Try to read grammar file if metadata points to a path
                    var text = await File.ReadAllTextAsync(gp, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(text)) body["grammar"] = text;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to read grammar from path {Path}", gp);
                }
            }

            // Remove nulls to keep payload clean
            var pruned = body.Where(kv => kv.Value != null)
                .ToDictionary(kv => kv.Key, kv => kv.Value);

            try
            {
                string endpoint = "/v1/chat/completions";
                // Capture the IHttpClientFactory-created client once to avoid multiple CreateClient calls during logging / sending.
                var client = Client;
                _logger.LogDebug("LlamaServerAdapter: about to POST to endpoint={Endpoint} base={Base} keys={Keys}",
                    endpoint, client.BaseAddress, string.Join(",", pruned.Keys));
                var start = DateTime.UtcNow;
                // Use the chat completions endpoint and messages array always (chat-style)
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = JsonContent.Create(pruned,
                        options: new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                };
                var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
                var duration = DateTime.UtcNow - start;
                _logger.LogDebug("LlamaServerAdapter: request took {Ms} ms (status={Status})", (int)duration.TotalMilliseconds, resp.StatusCode);
                
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("LlamaServerAdapter: non-success {Status} from server", resp.StatusCode);
                    var rawErr = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    _logger.LogDebug("LlamaServerAdapter: non-success body preview: {Preview}", rawErr?.Length > 500 ? rawErr.Substring(0, 500) + "..." : rawErr);
                    return new LLMResponse { Content = string.Empty };
                }

                var raw = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                // LOGGING ADDITION: surface the raw response so we can debug empty/whitespace outcomes.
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

                // Best-effort: strip common fences and try to extract generated string from JSON shapes
                var cleaned = StripMarkdownFences(raw);

                // Defensive: if the cleaned string is itself a quoted JSON string (double-serialized),
                // unescape it so sequences like "\n" become actual newlines before further processing.
                var trimmed = cleaned?.Trim() ?? string.Empty;
                if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
                {
                    try
                    {
                        // Deserialize the outer JSON string to unescape sequences
                        trimmed = JsonSerializer.Deserialize<string>(trimmed) ?? string.Empty;
                    }
                    catch
                    {
                        // ignore - leave trimmed as-is if it can't be deserialized to a string
                    }
                }

                // Collapse excessive blank lines to avoid massive newline-only payloads.
                trimmed = Regex.Replace(trimmed, @"(\r?\n){3,}", "\n\n");
                cleaned = trimmed;

                // DIAGNOSTIC/FALLBACK: if cleaned is empty (e.g. fence stripping removed content or trimming left nothing),
                // log both raw and cleaned previews and return the raw body as a fallback so callers can inspect it.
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

                    // Return raw (trimmed) to give callers something to parse / persist for debugging.
                    return new LLMResponse { Content = raw?.Trim() ?? string.Empty };
                }

                try
                {
                    using var doc = JsonDocument.Parse(cleaned);

                    // Attempt to capture finish_reason + usage metadata for diagnostics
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
                        // non-fatal: if extraction fails, continue without metadata
                    }

                    // NEW: handle alternative chat shapes used by some OSS chat templates (e.g. gpt-oss)
                    //  - root-level "messages": [{ role: "...", content: <string|object|array> }, ...]
                    //  - root-level "output" or "outputs": [{ "type": "message", "content": ... }, ...]
                    if (doc.RootElement.TryGetProperty("messages", out var messagesRoot) &&
                        messagesRoot.ValueKind == JsonValueKind.Array && messagesRoot.GetArrayLength() > 0)
                    {
                        // Prefer the last assistant/user message in messages array
                        for (int i = messagesRoot.GetArrayLength() - 1; i >= 0; i--)
                        {
                            var msgElem = messagesRoot[i];
                            if (msgElem.ValueKind != JsonValueKind.Object) continue;
                            if (msgElem.TryGetProperty("content", out var contentElem))
                            {
                                var extracted = ExtractContentFromJsonElement(contentElem);
                                if (!string.IsNullOrWhiteSpace(extracted))
                                    return new LLMResponse
                                    {
                                        Content = extracted,
                                        Metadata = meta.Where(kv => kv.Value != null)
                                            .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                                    };
                            }
                        }
                    }

                    if (doc.RootElement.TryGetProperty("output", out var outputRoot) &&
                        outputRoot.ValueKind == JsonValueKind.Array && outputRoot.GetArrayLength() > 0)
                    {
                        // Some templates wrap assistant messages inside outputs array
                        foreach (var outElem in outputRoot.EnumerateArray())
                        {
                            if (outElem.ValueKind != JsonValueKind.Object) continue;
                            if (outElem.TryGetProperty("content", out var contentElem))
                            {
                                var extracted = ExtractContentFromJsonElement(contentElem);
                                if (!string.IsNullOrWhiteSpace(extracted))
                                    return new LLMResponse
                                    {
                                        Content = extracted,
                                        Metadata = meta.Where(kv => kv.Value != null)
                                            .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                                    };
                            }
                            else if (outElem.TryGetProperty("message", out var messageElem) &&
                                     messageElem.ValueKind == JsonValueKind.Object &&
                                     messageElem.TryGetProperty("content", out var msgContent))
                            {
                                var extracted = ExtractContentFromJsonElement(msgContent);
                                if (!string.IsNullOrWhiteSpace(extracted))
                                    return new LLMResponse
                                    {
                                        Content = extracted,
                                        Metadata = meta.Where(kv => kv.Value != null)
                                            .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                                    };
                            }
                        }
                    }

                    // 1) chat-completions style: choices[0].message.content or choices[0].message.content.text
                    if (choicesElem.ValueKind == JsonValueKind.Array && choicesElem.GetArrayLength() > 0)
                    {
                        var firstChoice = choicesElem[0];
                        // choices[0].message.content (string/object/array)
                        if (firstChoice.TryGetProperty("message", out var message) &&
                            message.ValueKind == JsonValueKind.Object)
                        {
                            string? extracted = null;
        
                            // Try standard content field first
                            if (message.TryGetProperty("content", out var contentElem))
                            {
                                extracted = ExtractContentFromJsonElement(contentElem);
                            }

                            // FALLBACK: If content was empty or missing, grab the thought-stream block!
                            if (string.IsNullOrWhiteSpace(extracted) && message.TryGetProperty("reasoning_content", out var reasoningElem))
                            {
                                extracted = ExtractContentFromJsonElement(reasoningElem);
                            }

                            if (!string.IsNullOrWhiteSpace(extracted))
                                return new LLMResponse
                                {
                                    Content = extracted,
                                    Metadata = meta.Where(kv => kv.Value != null)
                                        .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                                };
                        }

                        // choices[0].delta.content (streaming partial)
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

                        // choices[0].text (fallback)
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

                    // 2) outputs[0].text (some servers)
                    if (doc.RootElement.TryGetProperty("outputs", out var outputs) &&
                        outputs.ValueKind == JsonValueKind.Array && outputs.GetArrayLength() > 0)
                    {
                        var out0 = outputs[0];
                        if (out0.TryGetProperty("text", out var text0) && text0.ValueKind == JsonValueKind.String)
                            return new LLMResponse { Content = text0.GetString() ?? cleaned };
                        if (out0.TryGetProperty("message", out var msg0) && msg0.ValueKind == JsonValueKind.Object &&
                            msg0.TryGetProperty("content", out var c0))
                        {
                            var extracted = ExtractContentFromJsonElement(c0);
                            if (!string.IsNullOrWhiteSpace(extracted))
                                return new LLMResponse { Content = extracted };
                        }
                    }

                    // 3) legacy / results / generated fields
                    if (doc.RootElement.TryGetProperty("results", out var results) &&
                        results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
                    {
                        var first = results[0];
                        if (first.TryGetProperty("content", out var contentElem))
                        {
                            var contentStr = contentElem.ValueKind == JsonValueKind.String
                                ? contentElem.GetString()
                                : contentElem.ToString();
                            return new LLMResponse { Content = contentStr ?? cleaned };
                        }

                        if (first.TryGetProperty("generated", out var gen))
                            return new LLMResponse { Content = gen.GetString() ?? cleaned };
                        if (first.TryGetProperty("text", out var textElem))
                            return new LLMResponse { Content = textElem.GetString() ?? cleaned };
                    }

                    if (doc.RootElement.TryGetProperty("result", out var resultElem))
                    {
                        if (resultElem.ValueKind == JsonValueKind.String)
                            return new LLMResponse { Content = resultElem.GetString() ?? cleaned };
                        if (resultElem.ValueKind == JsonValueKind.Array && resultElem.GetArrayLength() > 0)
                        {
                            var it = resultElem[0];
                            if (it.ValueKind == JsonValueKind.String)
                                return new LLMResponse { Content = it.GetString() ?? cleaned };
                            if (it.TryGetProperty("generated", out var g))
                                return new LLMResponse { Content = g.GetString() ?? cleaned };
                        }
                    }

                    if (doc.RootElement.TryGetProperty("generated", out var generatedElem))
                        return new LLMResponse { Content = generatedElem.GetString() ?? cleaned };
                    if (doc.RootElement.TryGetProperty("generated_text", out var genTextElem))
                        return new LLMResponse
                        {
                            Content = genTextElem.GetString() ?? cleaned,
                            Metadata = meta.Where(kv => kv.Value != null)
                                .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                        };

                    // Fallback: return cleaned raw body
                    return new LLMResponse { Content = cleaned };
                }
                catch (JsonException)
                {
                    // Not JSON => return cleaned text
                    return new LLMResponse { Content = cleaned };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LlamaServerAdapter: Exception while sending request to llama-server (will rethrow). BaseAddress={Base}", Client.BaseAddress);
                throw;
            }
        }

        // TODO: Convert to ILLMClient (LLMRequest, LLMResponse) to add streaming support?
        /// <summary>
        /// Streaming variant: opens an SSE stream to llama-server (stream=true) and invokes the provided callbacks
        /// for each incremental chunk (onDelta). When the stream finishes, invokes onComplete with the final assembled text.
        /// This method intentionally DOES NOT reference SignalR; it only reports tokens to caller via callbacks.
        /// </summary>
        public async Task StreamResponseAsync(
            LLMRequest? request,
            Func<string, Task>? onDelta,
            Func<string, Task>? onComplete,
            CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (onDelta == null) throw new ArgumentNullException(nameof(onDelta));
            if (onComplete == null) throw new ArgumentNullException(nameof(onComplete));

            var p = request.ModelSettings?.Prompt;

            // Build messages array similar to GetResponseAsync (string content)
            var messages = new List<Dictionary<string, object?>>();
            foreach (var m in request.History)
            {
                var role = (m.Role ?? "user").ToLowerInvariant();
                messages.Add(new Dictionary<string, object?>
                    { { "role", role }, { "content", m.Content ?? string.Empty } });
            }

            var body = new Dictionary<string, object?>
            {
                ["messages"] = messages,
                ["model"] = p?.Metadata != null && p.Metadata.TryGetValue("model", out var md)
                    ? md
                    : _config["LlamaServer:Local:ChatModel"],
                ["temperature"] = p?.Temperature,
                ["top_p"] = p?.TopP,
                ["top_k"] = p?.TopK,
                ["frequency_penalty"] = p?.FrequencyPenalty,
                ["presence_penalty"] = p?.PresencePenalty,
                ["thinking"] = p?.Thinking,
                ["reasoning_effort"] = p?.ReasoningEffort,
                ["max_tokens"] = p?.NumPredict ?? p?.MaxTokens,
                ["stream"] = true, // streaming request
                ["stop"] = p?.Stop,
                ["seed"] = p?.Seed
            };

            // Prune nulls
            var pruned = body.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value);

            // Send request with ResponseHeadersRead to begin streaming
            var endpoint = "/v1/chat/completions";
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(pruned,
                    options: new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
            };

            using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException($"Streaming request failed: {resp.StatusCode} - {err}");
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream);

            var accumulated = new System.Text.StringBuilder();
            var accumulatedAnalysis = new System.Text.StringBuilder();
            // markers matching chat template
            const string analysisStartMarker = "<|start|>assistant<|channel|>analysis<|message|>";
            const string analysisEndMarker = "<|end|>";
            const string finalStartMarker = "<|start|>assistant<|channel|>final<|message|>";

            // SSE frames: lines that start with "data: " contain JSON payloads. Final sentinel may be "[DONE]".
            while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null) break;
                line = line.Trim();
                if (string.IsNullOrEmpty(line)) continue;

                // typical SSE: "data: { ...json... }"
                if (line.StartsWith("data:"))
                {
                    var payload = line.Length > 5 ? line.Substring(5).Trim() : string.Empty;
                    if (string.IsNullOrEmpty(payload)) continue;
                    // Some servers send "[DONE]" to signal end
                    if (payload == "[DONE]") break;

                    try
                    {
                        using var doc = JsonDocument.Parse(payload);
                        var root = doc.RootElement;
                        // Try common streaming shapes
                        string? deltaText = null;
                        if (root.TryGetProperty("choices", out var choices) &&
                            choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                        {
                            var first = choices[0];
                            if (first.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                            {
                                // delta.content may be string or object/parts; prefer string when present
                                if (delta.TryGetProperty("content", out var dcontent) && dcontent.ValueKind == JsonValueKind.String)
                                {
                                    deltaText = dcontent.GetString();
                                }
                                // FALLBACK: Grab streaming thought tokens so the chat UI stays alive!
                                else if (delta.TryGetProperty("reasoning_content", out var dread) && dread.ValueKind == JsonValueKind.String)
                                {
                                    deltaText = dread.GetString();
                                }
                                else if (delta.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object &&
                                         m.TryGetProperty("content", out var mcont) && mcont.ValueKind == JsonValueKind.String)
                                {
                                    deltaText = mcont.GetString();
                                }
                            }

                            // fallback: choices[0].message.content (sometimes used in full events)
                            if (deltaText == null && first.TryGetProperty("message", out var message) &&
                                message.ValueKind == JsonValueKind.Object)
                            {
                                if (message.TryGetProperty("content", out var msgContent) &&
                                    msgContent.ValueKind == JsonValueKind.String)
                                {
                                    deltaText = msgContent.GetString();
                                }
                            }
                        }

                        // another variant: outputs[0].delta.content
                        if (deltaText == null && root.TryGetProperty("outputs", out var outputs) &&
                            outputs.ValueKind == JsonValueKind.Array && outputs.GetArrayLength() > 0)
                        {
                            var out0 = outputs[0];
                            if (out0.TryGetProperty("delta", out var outDelta) && outDelta.ValueKind == JsonValueKind.Object)
                            {
                                if (outDelta.TryGetProperty("content", out var oc) && oc.ValueKind == JsonValueKind.String)
                                    deltaText = oc.GetString();
                            }

                            // some OSS servers may include plain "text" on outputs
                            if (deltaText == null && out0.TryGetProperty("text", out var outText) && outText.ValueKind == JsonValueKind.String)
                            {
                                deltaText = outText.GetString();
                            }
                        }

                        if (!string.IsNullOrEmpty(deltaText))
                        {
                            // Detect analysis vs final markers inside the delta text.
                            // We may receive partial pieces that include only fragments of the markers; so
                            // accumulate and scan for markers.
                            accumulated.Append(deltaText);

                            var accStr = accumulated.ToString();

                            // If analysis markers are present, extract analysis chunks and emit them as analysis deltas.
                            int aStart = accStr.IndexOf(analysisStartMarker, StringComparison.Ordinal);
                            int aEnd = accStr.IndexOf(analysisEndMarker, StringComparison.Ordinal);
                            int fStart = accStr.IndexOf(finalStartMarker, StringComparison.Ordinal);

                            if (aStart >= 0 && aEnd > aStart)
                            {
                                // extract analysis between markers
                                var analysis = accStr.Substring(aStart + analysisStartMarker.Length, aEnd - (aStart + analysisStartMarker.Length));
                                accumulatedAnalysis.Append(analysis);
                                // emit analysis delta JSON
                                var msg = System.Text.Json.JsonSerializer.Serialize(new { type = "analysis", text = analysis });
                                await onDelta(msg).ConfigureAwait(false);

                                // remove consumed portion up to analysisEnd
                                accumulated.Clear();
                                accumulated.Append(accStr.Substring(aEnd + analysisEndMarker.Length));
                                accStr = accumulated.ToString();
                                // after removing analysis block, continue to check for final start in leftover
                                fStart = accStr.IndexOf(finalStartMarker, StringComparison.Ordinal);
                            }

                            // If we find final start marker, anything after it is final content (partial or full)
                           if (aStart >= 0 && aEnd > aStart)
                            {
                                // extract analysis between markers
                                var analysis = accStr.Substring(aStart + analysisStartMarker.Length, aEnd - (aStart + analysisStartMarker.Length));
                                accumulatedAnalysis.Append(analysis);
                                // (do not emit structured JSON here to avoid breaking existing callers/tests)
                                // We keep analysis in accumulatedAnalysis for potential future use.
                                // remove consumed portion up to analysisEnd
                                accumulated.Clear();
                                accumulated.Append(accStr.Substring(aEnd + analysisEndMarker.Length));
                                accStr = accumulated.ToString();
                                // after removing analysis block, continue to check for final start in leftover
                                fStart = accStr.IndexOf(finalStartMarker, StringComparison.Ordinal);
                            }

                            // If we find final start marker, anything after it is final content (partial or full)
                            if (fStart >= 0)
                            {
                                var finalPart = accStr.Substring(fStart + finalStartMarker.Length);
                                // do not emit structured JSON; emit raw final part so callers receive plain-text deltas
                                await onDelta(finalPart).ConfigureAwait(false);
                                // keep accumulated as-is (finalPart might continue to grow)
                            }
                            else
                            {
                                // No explicit final marker — emit the raw delta text (existing behavior expected by tests/callers)
                                await onDelta(deltaText).ConfigureAwait(false);
                            }

                            // NOTE: we intentionally do NOT emit JSON-typed compatibility messages here.
                            // This keeps the streaming contract identical to prior behavior so tests/passive callers are not broken.
                        }
                    }
                    catch (JsonException)
                    {
                        // ignore parse errors for non-JSON SSE payloads
                        // fallback: emit raw text as partial
                        if (!string.IsNullOrEmpty(payload))
                        {
                            var msgPartial = JsonSerializer.Serialize(new { type = "partial", text = payload });
                            await onDelta(msgPartial).ConfigureAwait(false);
                        }
                    }
                }
            }

            // On finish, deliver assembled text (plain final assembled)
            var final = accumulated.ToString();
            // emit final as onComplete (raw final text)
            await onComplete(final).ConfigureAwait(false);
        }

        // Simple heuristic token counter fallback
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
            // remove ```json ... ``` or ``` ... ``` fences
            var trimmed = s.Trim();
            if ((trimmed.StartsWith("```json") || trimmed.StartsWith("```")) && trimmed.Contains("```"))
            {
                // find first newline after opening fence
                var firstNewline = trimmed.IndexOf('\n');
                if (firstNewline >= 0)
                {
                    // remove the opening fence line
                    var withoutOpen = trimmed.Substring(firstNewline + 1);
                    // remove trailing fence if present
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


        // Helper to centralize extraction logic (handles string/object/array shapes)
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

                // Some OSS shapes use {"parts": [ ... ]} or nested "content" object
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

                // Last resort: return raw JSON text of the object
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

            // fallback: raw text
            return contentElem.GetRawText();
        }
    }
}