using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Adapters.Adapters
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

        public LlamaServerAdapter(IHttpClientFactory httpFactory, ILogger<LlamaServerAdapter> logger,
            IConfiguration config, string clientName = "LlamaServer.Local")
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
                // Normalize roles: server expects "system", "user", "assistant", etc.
                var role = (m.Role ?? "user").ToLowerInvariant();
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

            // Keep a fallback "prompt" for providers which still support that field (but primary payload is messages)
            body["prompt"] = prompt;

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
            body["max_tokens"] = p?.NumPredict ?? p?.MaxTokens;
            body["stream"] = p?.Stream;
            body["seed"] = p?.Seed;
            body["stop"] = p?.Stop;
            // Map CachePrompt/SlotId from PromptSettings if provided; otherwise omit defaults so payload stays compact.
            // cache_prompt defaults to false, slot_id defaults to 0 when caller doesn't set them.
            body["cache_prompt"] = p?.CachePrompt ?? false;
            body["slot_id"] = p?.SlotId ?? 0;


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
                _logger.LogDebug("LlamaServerAdapter: POST /v1/chat/completions keys={Keys}",
                    string.Join(",", pruned.Keys));
                var start = DateTime.UtcNow;
                // Use the chat completions endpoint and messages array always (chat-style)
                string endpoint = "/v1/chat/completions";
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = JsonContent.Create(pruned,
                        options: new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                };
                var resp = await Client.SendAsync(req, cancellationToken).ConfigureAwait(false);
                var duration = DateTime.UtcNow - start;
                _logger.LogDebug("LlamaServerAdapter: request took {Ms} ms", (int)duration.TotalMilliseconds);

                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("LlamaServerAdapter: non-success {Status} from server", resp.StatusCode);
                    var rawErr = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    return new LLMResponse { Content = string.Empty };
                }

                var raw = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                
                // LOGGING ADDITION: surface the raw response so we can debug empty/whitespace outcomes.
                try
                {
                    var preview = raw?.Length > 200 ? raw.Substring(0, 200) + "..." : raw;
                    _logger.LogDebug("LlamaServerAdapter: raw response status={Status}, length={Len}, preview={Preview}",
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
                        _logger.LogWarning("LlamaServerAdapter: cleaned response is empty after stripping/trim. Returning raw body as fallback. rawLen={LenRaw}, cleanedLen={LenClean}, rawPreview={Preview}",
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
                    try
                    {
                        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                            choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                        {
                            var firstChoice = choices[0];
                            if (firstChoice.ValueKind == JsonValueKind.Object &&
                                firstChoice.TryGetProperty("finish_reason", out var finishReasonElem) &&
                                finishReasonElem.ValueKind == JsonValueKind.String)
                            {
                                meta["finish_reason"] = finishReasonElem.GetString();
                            }
                        }

                        if (doc.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                        {
                            if (usage.TryGetProperty("completion_tokens", out var ct) && ct.ValueKind == JsonValueKind.Number)
                                meta["usage_completion_tokens"] = ct.GetRawText();
                            if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.ValueKind == JsonValueKind.Number)
                                meta["usage_prompt_tokens"] = pt.GetRawText();
                            if (usage.TryGetProperty("total_tokens", out var tt) && tt.ValueKind == JsonValueKind.Number)
                                meta["usage_total_tokens"] = tt.GetRawText();
                        }
                    }
                    catch
                    {
                        // non-fatal: if extraction fails, continue without metadata
                    }

                    // 1) chat-completions style: choices[0].message.content or choices[0].message.content.text
                    if (doc.RootElement.TryGetProperty("choices", out var choicesElem) &&
                        choicesElem.ValueKind == JsonValueKind.Array && choicesElem.GetArrayLength() > 0)
                    {
                        var firstChoice = choicesElem[0];
                        // choices[0].message.content (string)
                        if (firstChoice.TryGetProperty("message", out var message) &&
                            message.ValueKind == JsonValueKind.Object)
                        {
                            if (message.TryGetProperty("content", out var contentElem))
                            {
                                // content could be string or object with text
                                if (contentElem.ValueKind == JsonValueKind.String)
                                    return new LLMResponse { Content = contentElem.GetString() ?? cleaned, Metadata = meta.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty) };
                                if (contentElem.ValueKind == JsonValueKind.Object &&
                                    contentElem.TryGetProperty("text", out var txt))
                                    return new LLMResponse { Content = txt.GetString() ?? cleaned, Metadata = meta.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty) };
                            }
                        }

                        // choices[0].delta.content (streaming partial)
                        if (firstChoice.TryGetProperty("delta", out var delta) &&
                            delta.ValueKind == JsonValueKind.Object &&
                            delta.TryGetProperty("content", out var deltaContent))
                        {
                            if (deltaContent.ValueKind == JsonValueKind.String)
                                return new LLMResponse { Content = deltaContent.GetString() ?? cleaned, Metadata = meta.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty) };
                        }

                        // choices[0].text (fallback)
                        if (firstChoice.TryGetProperty("text", out var textFallback) &&
                            textFallback.ValueKind == JsonValueKind.String)
                        {
                            return new LLMResponse { Content = textFallback.GetString() ?? cleaned, Metadata = meta.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty) };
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
                            if (c0.ValueKind == JsonValueKind.String)
                                return new LLMResponse { Content = c0.GetString() ?? cleaned };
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
                        return new LLMResponse { Content = genTextElem.GetString() ?? cleaned, Metadata = meta.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty) };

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
                _logger.LogError(ex, "LlamaServerAdapter: request failed");
                throw;
            }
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

        // Simple heuristic token counter fallback
        public Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId,
            CancellationToken cancellationToken = default)
        {
            if (messages == null) return Task.FromResult(0);
            var totalChars = messages.SelectMany(m => m.Contents).Sum(p => p.Text?.Length ?? 0);
            var estimated = (int)Math.Ceiling(totalChars / 4.0);
            return Task.FromResult(estimated);
        }

        // TODO: Convert to ILLMClient (LLMRequest, LLMResponse) to add streaming support?
        /// <summary>
        /// Streaming variant: opens an SSE stream to llama-server (stream=true) and invokes the provided callbacks
        /// for each incremental chunk (onDelta). When the stream finishes, invokes onComplete with the final assembled text.
        /// This method intentionally DOES NOT reference SignalR; it only reports tokens to caller via callbacks.
        /// </summary>
        public async Task StreamResponseAsync(
            LLMRequest request,
            Func<string, Task> onDelta,
            Func<string, Task> onComplete,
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
                ["max_tokens"] = p?.NumPredict ?? p?.MaxTokens,
                ["stream"] = true, // streaming request
                ["stop"] = p?.Stop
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

            // Read SSE stream lines
            using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream);

            var accumulated = new System.Text.StringBuilder();
            // SSE frames: lines that start with "data: " contain JSON payloads. Final sentinel may be "[DONE]".
            while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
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
                                if (delta.TryGetProperty("content", out var dcontent) &&
                                    dcontent.ValueKind == JsonValueKind.String)
                                {
                                    deltaText = dcontent.GetString();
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
                            if (out0.TryGetProperty("delta", out var outDelta) &&
                                outDelta.ValueKind == JsonValueKind.Object)
                            {
                                if (outDelta.TryGetProperty("content", out var oc) &&
                                    oc.ValueKind == JsonValueKind.String)
                                    deltaText = oc.GetString();
                            }
                        }

                        if (!string.IsNullOrEmpty(deltaText))
                        {
                            // accumulate and notify caller
                            accumulated.Append(deltaText);
                            await onDelta(deltaText).ConfigureAwait(false);
                        }
                    }
                    catch (JsonException)
                    {
                        // ignore parse errors for non-JSON SSE payloads
                    }
                }
            }

            // On finish, deliver assembled text
            var final = accumulated.ToString();
            await onComplete(final).ConfigureAwait(false);
        }
    }
}