using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Chat.Adapters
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

        public LlamaServerAdapter(IHttpClientFactory httpFactory, ILogger<LlamaServerAdapter> logger, IConfiguration config, string clientName = "LlamaServer.Local")
        {
            _httpFactory = httpFactory ?? throw new ArgumentNullException(nameof(httpFactory));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _clientName = clientName;
        }

        private HttpClient Client => _httpFactory.CreateClient(_clientName);

        public IReadOnlyDictionary<string, string> Attributes => new Dictionary<string, string> { { "Provider", "llama-server" } };

        public async Task<LLMResponse> GetResponseAsync(LLMRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            // Build a single prompt string: system + user/assistant lines
            var system = request.History.FirstOrDefault(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))?.Content ?? string.Empty;
            var others = request.History.Where(m => !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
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
                
                // Use a plain string for content (llama-server accepts a string or an array).
                // Sending a nested object caused "Expected 'content' to be a string or an array" errors.
                messages.Add(new Dictionary<string, object?>
                {
                    { "role", role },
                    { "content", m.Content ?? string.Empty }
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
            // 3) Else (no reasoning effort and no explicit thinking) — user selected "None" in UI — send thinking=false
            if (p?.Thinking != null)
            {
                templateKwargs["thinking"] = p.Thinking.Value;
            }
            else if (!string.IsNullOrWhiteSpace(p?.ReasoningEffort))
            {
                // include reasoning effort but do not set thinking flag — server will decide behavior
                templateKwargs["reasoning_effort"] = p!.ReasoningEffort;
            }
            else if (p != null)
            {
                // No reasoningEffort and no explicit Thinking value -> user likely picked "None".
                // Explicitly instruct model/backend to disable thinking (server defaults to enabled).
                templateKwargs["thinking"] = false;
            }

            if (templateKwargs.Count > 0) body["chat_template_kwargs"] = templateKwargs;
            
            // Optional fallback: if a provider/model requires explicit prompt tokens, prepend to system message.
            // Use Metadata["requires_think_token"] = "true" on configuration to enable this behavior.
            if (p?.Metadata != null && p.Metadata.TryGetValue("requires_think_token", out var req) && req == "true" && p.Thinking.HasValue)
            {
                var token = p.Thinking.Value ? "/think" : "/no_think";
                // Prepend to the first system message (if exists) or to a new system message at the beginning.
                if (request.History != null && request.History.Count > 0 && string.Equals(request.History[0].Role, "system", StringComparison.OrdinalIgnoreCase))
                {
                    // mutate the first history item content (safe: LLMRequest usually built per-call)
                    request.History[0] = request.History[0] with { Content = token + "\n" + request.History[0].Content };
                }
                else
                {
                    // insert a system token message at start
                    var tokenMsg = new LLMMessage { Role = "system", Content = token };
                    var newHist = new List<LLMMessage> { tokenMsg };
                    newHist.AddRange(request.History);
                    request.History = newHist;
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
            body["cache_prompt"] = false;
            body["slot_id"] = 0;
            
            
            // Include grammar if provided
            if (!string.IsNullOrWhiteSpace(p?.Grammar))
            {
                body["grammar"] = p!.Grammar;
            }
            else if (p?.Metadata != null && p.Metadata.TryGetValue("grammarPath", out var gp) && !string.IsNullOrWhiteSpace(gp))
            {
                try
                {
                    // Try to read grammar file if metadata points to a path
                    var text = await System.IO.File.ReadAllTextAsync(gp, cancellationToken).ConfigureAwait(false);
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

                // Best-effort: strip common fences and try to extract generated string from JSON shapes
                var cleaned = StripMarkdownFences(raw);
                try
                {
                    using var doc = JsonDocument.Parse(cleaned);

                    // 1) chat-completions style: choices[0].message.content or choices[0].message.content.text
                    if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                        choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                    {
                        var firstChoice = choices[0];
                        // choices[0].message.content (string)
                        if (firstChoice.TryGetProperty("message", out var message) &&
                            message.ValueKind == JsonValueKind.Object)
                        {
                            if (message.TryGetProperty("content", out var contentElem))
                            {
                                // content could be string or object with text
                                if (contentElem.ValueKind == JsonValueKind.String)
                                    return new LLMResponse { Content = contentElem.GetString() ?? cleaned };
                                if (contentElem.ValueKind == JsonValueKind.Object &&
                                    contentElem.TryGetProperty("text", out var txt))
                                    return new LLMResponse { Content = txt.GetString() ?? cleaned };
                            }
                        }

                        // choices[0].delta.content (streaming partial)
                        if (firstChoice.TryGetProperty("delta", out var delta) &&
                            delta.ValueKind == JsonValueKind.Object &&
                            delta.TryGetProperty("content", out var deltaContent))
                        {
                            if (deltaContent.ValueKind == JsonValueKind.String)
                                return new LLMResponse { Content = deltaContent.GetString() ?? cleaned };
                        }

                        // choices[0].text (fallback)
                        if (firstChoice.TryGetProperty("text", out var textFallback) &&
                            textFallback.ValueKind == JsonValueKind.String)
                        {
                            return new LLMResponse { Content = textFallback.GetString() ?? cleaned };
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
                        return new LLMResponse { Content = genTextElem.GetString() ?? cleaned };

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
        public Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId, CancellationToken cancellationToken = default)
        {
            if (messages == null) return Task.FromResult(0);
            var totalChars = messages.SelectMany(m => m.Contents).Sum(p => p.Text?.Length ?? 0);
            var estimated = (int)Math.Ceiling(totalChars / 4.0);
            return Task.FromResult(estimated);
        }
    }
}