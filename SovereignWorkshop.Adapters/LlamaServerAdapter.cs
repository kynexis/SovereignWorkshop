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

            // Safely evaluate Content object for system prompt construction
            var systemObj = request.History
                .FirstOrDefault(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))?.Content;
            var system = systemObj is string sysStr ? sysStr : (systemObj?.ToString() ?? string.Empty);

            var others = request.History
                .Where(m => !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
                .Select(m =>
                {
                    var contentStr = m.Content is string s ? s : (m.Content?.ToString() ?? string.Empty);
                    return $"{(m.Role ?? "user").ToUpperInvariant()}: {contentStr}";
                });
            var prompt = (system + "\n\n" + string.Join("\n\n", others)).Trim();

            var p = request.ModelSettings?.Prompt;

            // Build request body with snake_case fields expected by llama-server
            var body = new Dictionary<string, object?>();

            // Assemble message payload using normalized roles and multi-modal handlers
            body["messages"] = request.History.Select(m => new Dictionary<string, object?>
            {
                { "role", NormalizeRole(m.Role) },
                { "content", ProcessMessageContentWithImages(m.Content) }
            }).ToList();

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
                body["reasoning_format"] = "none";
            }

            // Keep the standard reasoning_effort on the top-level body only if you are routing
            // to external OpenAI endpoints or specialized models that support it natively.
            if (!string.IsNullOrWhiteSpace(p?.ReasoningEffort))
            {
                body["reasoning_effort"] = p!.ReasoningEffort;
            }
            else if (p?.Thinking != null)
            {
                body["reasoning_effort"] = p!.Thinking.Value ? "high" : "low";
            }

            // Optional fallback: manual prompt injection for models that do not use Jinja templates
            if (p?.Metadata != null && p.Metadata.TryGetValue("requires_think_token", out var reqFlag) &&
                reqFlag == "true" && p.Thinking.HasValue)
            {
                var token = p.Thinking.Value ? "/think" : "/no_think";
                if (request.History != null && request.History.Count > 0 && string.Equals(request.History[0].Role,
                        "system", StringComparison.OrdinalIgnoreCase))
                {
                    request.History[0].Content =
                        token + "\n" + (request.History[0].Content?.ToString() ?? string.Empty);
                }
                else
                {
                    var tokenMsg = new LLMMessage { Role = "system", Content = token };
                    request.History.Insert(0, tokenMsg);
                }
            }

            // Standard generation parameters
            body["temperature"] = p?.Temperature;
            body["top_p"] = p?.TopP;
            body["top_k"] = p?.TopK;
            body["frequency_penalty"] = p?.FrequencyPenalty;
            body["presence_penalty"] = p?.PresencePenalty;
            body["thinking"] = p?.Thinking;
            body["max_tokens"] = p?.NumPredict ?? p?.MaxTokens;
            body["stream"] = p?.Stream;
            body["seed"] = p?.Seed;
            body["stop"] = p?.Stop;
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
                var client = Client;
                _logger.LogDebug("LlamaServerAdapter: about to POST to endpoint={Endpoint} base={Base} keys={Keys}",
                    endpoint, client.BaseAddress, string.Join(",", pruned.Keys));
                var start = DateTime.UtcNow;

                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = JsonContent.Create(pruned,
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
                    return new LLMResponse { Content = string.Empty };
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
                        // non-fatal
                    }

                    // Standard chat-completions extraction: choices[0].message.content, message.reasoning_content, delta.content, or text
                    if (choicesElem.ValueKind == JsonValueKind.Array && choicesElem.GetArrayLength() > 0)
                    {
                        var firstChoice = choicesElem[0];
                        if (firstChoice.TryGetProperty("message", out var message) &&
                            message.ValueKind == JsonValueKind.Object)
                        {
                            string? extracted = null;

                            if (message.TryGetProperty("content", out var contentElem))
                            {
                                extracted = ExtractContentFromJsonElement(contentElem);
                            }

                            if (string.IsNullOrWhiteSpace(extracted) &&
                                message.TryGetProperty("reasoning_content", out var reasoningElem))
                            {
                                extracted = ExtractContentFromJsonElement(reasoningElem);
                            }

                            // Strip markdown fences from the extracted content (not the raw JSON)
                            if (!string.IsNullOrWhiteSpace(extracted))
                            {
                                extracted = StripMarkdownFences(extracted);
                            }

                            if (!string.IsNullOrWhiteSpace(extracted))
                                return new LLMResponse
                                {
                                    Content = extracted,
                                    Metadata = meta.Where(kv => kv.Value != null)
                                        .ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
                                };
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
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "LlamaServerAdapter: Exception while sending request to llama-server (will rethrow). BaseAddress={Base}",
                    Client.BaseAddress);
                throw;
            }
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

            requestBody["messages"] = request.History.Select(m => new Dictionary<string, object?>
            {
                { "role", NormalizeRole(m.Role) },
                { "content", ProcessMessageContentWithImages(m.Content) }
            }).ToList();

            requestBody["temperature"] = p?.Temperature ?? 0.2;
            requestBody["top_p"] = p?.TopP ?? 0.95;
            requestBody["top_k"] = p?.TopK ?? 40;
            requestBody["presence_penalty"] = p?.PresencePenalty ?? 0.0;
            requestBody["frequency_penalty"] = p?.FrequencyPenalty ?? 0.0;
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
        
        // HELPER METHODS          

        private static string NormalizeRole(string? rawRole)
        {
            var role = (rawRole ?? "user").ToLowerInvariant();
            return role switch
            {
                "developer" or "system" => "system",
                "assistant" or "model" => "assistant",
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
                if (p.Metadata.TryGetValue("reasoning_budget_tokens", out var budgetStr) && int.TryParse(budgetStr, out var budget))
                {
                    body["reasoning_budget_tokens"] = budget;
                }
                else if (p.Metadata.TryGetValue("thinking_budget_tokens", out var thinkBudgetStr) && int.TryParse(thinkBudgetStr, out var thinkBudget))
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
                    var base64Image = imageMatch.Groups["base64"].Value;
                    var textContent = ImageMarkerRegex.Replace(contentStr, "").Trim();

                    return new List<object>
                    {
                        new { type = "text", text = textContent },
                        new { type = "image_url", image_url = new { url = $"data:image/jpeg;base64,{base64Image}" } }
                    };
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
    }
}