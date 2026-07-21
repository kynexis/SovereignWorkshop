using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services.MCP;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Services.Agentic;

public record AgenticResult(
    string Content,
    int Iterations,
    List<ToolCallResult> ToolResults,
    bool HitMaxIterations,
    List<CompactionSummary> CompactionSummaries);

public record CompactionSummary(string Summary, int CompactedMessageCount);

public record ToolCallResult(
    string ToolCallId,
    string ToolName,
    string Arguments,
    string Result);

public class AgenticExecutor
{
    readonly ILLMClient _llmClient;
    readonly IMcpService _mcpService;
    readonly ILogger<AgenticExecutor> _logger;
    readonly IContextPruner? _contextPruner;
    readonly IContextCompactor? _contextCompactor;
    readonly ISessionRepository? _sessionRepository;
    readonly int _compactionThresholdTokens;
    readonly int _maxOutputChars;
    readonly List<CompactionSummary> _compactionSummaries = new();

    // Hermes-format tool call markers — support both Unicode block and XML-style [] brackets
    static readonly string ToolOpen = new(new[] { '\u2591', '{' });
    static readonly string ToolClose = new(new[] { '}', '\u2591' });
    static readonly Regex ToolCallRegex = new(
        @"(?:[\u2581\u2591]\{(.*?)\}[\u2581\u2591]|<tool_call>(.*?)</tool_call>)",
        RegexOptions.Singleline | RegexOptions.Compiled);

    const string FormatErrorTool = "_format_error";
    const int MaxConsecutiveErrors = 3;

    static readonly string ReasoningHiddenNudge =
    "[System Automated Message]: It appears you attempted to make a tool call inside your reasoning/thinking block. " +
    "Tool calls must be placed in the standard output block outside of thinking. " +
    "Please close your thinking state and emit your `<tool_call>` JSON block now.";

    public AgenticExecutor(
        ILLMClient llmClient,
        IMcpService mcpService,
        ILogger<AgenticExecutor> logger,
        IContextPruner? contextPruner = null,
        IContextCompactor? contextCompactor = null,
        ISessionRepository? sessionRepository = null,
        IOptions<SelectivePrunerOptions>? prunerOptions = null)
    {
        _llmClient = llmClient;
        _mcpService = mcpService;
        _logger = logger;
        _contextPruner = contextPruner;
        _contextCompactor = contextCompactor;
        _sessionRepository = sessionRepository;
        _compactionThresholdTokens = prunerOptions?.Value.CompactionThresholdTokens ?? 85_000;
        _maxOutputChars = prunerOptions?.Value.MaxOutputChars ?? 3_000;
    }

    public virtual async Task<AgenticResult> ExecuteAsync(
        string prompt,
        string? systemInstruction,
        int slotId,
        string[]? toolNames = null,
        int maxIterations = 50,
        CancellationToken ct = default,
        Dictionary<string, Func<string, CancellationToken, Task<string>>>? builtInTools = null,
        List<LLMMessage>? previousMessages = null)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt cannot be empty.", nameof(prompt));

        // System instruction is pre-composed by the caller (includes tools, workspace context, agentic instructions)
        var effectiveSystem = systemInstruction;

        var history = new List<LLMMessage>();

        if (!string.IsNullOrWhiteSpace(effectiveSystem))
        {
            history.Add(new LLMMessage
            {
                Role = "system",
                Content = effectiveSystem.Trim()
            });
        }

        if (previousMessages != null && previousMessages.Count > 0)
        {
            history.AddRange(previousMessages);
        }

        history.Add(new LLMMessage
        {
            Role = "user",
            Content = prompt
        });

        var allToolResults = new List<ToolCallResult>();
        string finalContent = string.Empty;
        int consecutiveErrors = 0;
        bool lastResponseHadToolCalls = false;

        for (int i = 0; i < maxIterations; i++)
        {
            _logger.LogInformation("AgenticExecutor iteration {Iteration}/{MaxIterations} for slot {SlotId}", i + 1, maxIterations, slotId);

            var request = new LLMRequest
            {
                History = history,
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings
                    {
                        SlotId = slotId,
                        Temperature = 0.6f,
                        TopP = 0.95f,
                        TopK = 20,
                        PresencePenalty = 0.0f,
                        FrequencyPenalty = 0.0f,
                        Thinking = true,
                        ReasoningBudgetTokens = 4096,
                        MaxTokens = 8192
                    }
                }
            };

            LLMResponse response;
            try
            {
                response = await _llmClient.GetResponseAsync(request, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AgenticExecutor: LLM request failed on iteration {Iteration}", i + 1);
                return new AgenticResult(
                    $"Error during agent execution: {ex.Message}",
                    i + 1,
                    allToolResults,
                    false,
                    new List<CompactionSummary>());
            }

            finalContent = response.Content ?? string.Empty;

            // Detect tool call hidden in reasoning block
            if (string.IsNullOrWhiteSpace(finalContent) && !string.IsNullOrWhiteSpace(response.ReasoningContent))
            {
                consecutiveErrors++;
                if (consecutiveErrors >= MaxConsecutiveErrors)
                {
                    _logger.LogWarning("AgenticExecutor: circuit breaker tripped after {Count} consecutive errors for slot {SlotId}", consecutiveErrors, slotId);
                    return new AgenticResult(
                        "The agent encountered consecutive formatting errors and paused. Please try rephrasing your request.",
                        i + 1,
                        allToolResults,
                        false,
                        new List<CompactionSummary>());
                }
                _logger.LogInformation("AgenticExecutor: tool call hidden in reasoning on iteration {Iteration}, nudging model", i + 1);
                history.Add(new LLMMessage { Role = "assistant", Content = response.ReasoningContent });
                history.Add(new LLMMessage { Role = "user", Content = ReasoningHiddenNudge });
                continue;
            }

            // Post-hoc tool call extraction from content
            var toolCalls = ExtractToolCalls(finalContent);

            if (toolCalls.Count == 0)
            {
                consecutiveErrors = 0;
                lastResponseHadToolCalls = false;
                _logger.LogInformation("AgenticExecutor: no tool calls on iteration {Iteration}, returning final answer", i + 1);
                return new AgenticResult(finalContent, i + 1, allToolResults, false, new List<CompactionSummary>());
            }

            lastResponseHadToolCalls = true;

            // Execute all tool calls in parallel
            var executionTasks = toolCalls.Select(async tc =>
            {
                string result;
                try
                {
                    if (tc.FunctionName == FormatErrorTool)
                    {
                        result = BuildFormatErrorMessage(tc.ArgumentsJson);
                    }
                    else if (tc.FunctionName == "unknown")
                    {
                        result = "{\"error\":\"Failed to parse tool call arguments. Ensure your JSON is valid and all backslashes/quotes are correctly escaped.\"}";
                    }
                    else if (builtInTools != null && builtInTools.TryGetValue(tc.FunctionName, out var handler))
                    {
                        result = await handler(tc.ArgumentsJson, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        result = await _mcpService.ExecuteToolAsync(tc.FunctionName, tc.ArgumentsJson, ct)
                            .ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "AgenticExecutor: tool {ToolName} failed", tc.FunctionName);
                    result = $"Error executing tool '{tc.FunctionName}': {ex.Message}";
                }
                return new ToolCallResult(tc.Id, tc.FunctionName, tc.ArgumentsJson, result ?? string.Empty);
            });

            var iterationResults = (await Task.WhenAll(executionTasks)).ToList();
            allToolResults.AddRange(iterationResults);

            // Check for format errors to update circuit breaker
            bool hasFormatError = iterationResults.Any(tr => tr.ToolName == FormatErrorTool);
            if (hasFormatError)
            {
                consecutiveErrors++;
                if (consecutiveErrors >= MaxConsecutiveErrors)
                {
                    _logger.LogWarning("AgenticExecutor: circuit breaker tripped after {Count} consecutive errors for slot {SlotId}", consecutiveErrors, slotId);
                    return new AgenticResult(
                        "The agent encountered consecutive formatting errors and paused. Please try rephrasing your request.",
                        i + 1,
                        allToolResults,
                        false,
                        new List<CompactionSummary>());
                }
            }
            else
            {
                consecutiveErrors = 0;
            }

            // Add assistant message with raw content (preserves tool call markers for model context)
            history.Add(new LLMMessage
            {
                Role = "assistant",
                Content = finalContent
            });

            // Append tool results as separate tool messages for proper role alternation
            foreach (var tr in iterationResults)
            {
                var argsPreview = tr.Arguments.Length > 200 ? tr.Arguments[..200] : tr.Arguments;
                history.Add(new LLMMessage
                {
                    Role = "tool",
                    Content = $"[tool:{tr.ToolName}|args:{argsPreview}]\n{tr.Result}"
                });
            }

            // In-loop context pruning check
            if (_contextPruner != null)
            {
                var estimatedTokens = _contextPruner.EstimateTokens(history);
                if (estimatedTokens >= _compactionThresholdTokens)
                {
                    var pruned = _contextPruner.Prune(history, _maxOutputChars);
                    if (pruned > 0)
                    {
                        _logger.LogInformation("AgenticExecutor: pruned {Pruned} tool output(s) at iteration {Iteration} (estimated tokens: {Tokens})",
                            pruned, i + 1, estimatedTokens);
                    }
                }
            }

            _logger.LogInformation("AgenticExecutor: received {ToolCallCount} tool call(s) on iteration {Iteration}: {ToolNames}",
                toolCalls.Count, i + 1, string.Join(", ", toolCalls.Select(tc => tc.FunctionName)));
        }

        _logger.LogWarning("AgenticExecutor: hit max iterations ({Max}) for slot {SlotId}", maxIterations, slotId);

        // If last response had tool calls, force a synthesis pass so we return actual findings
        if (lastResponseHadToolCalls)
        {
            _logger.LogInformation("AgenticExecutor: last response had tool calls, forcing synthesis pass for slot {SlotId}", slotId);
            history.Add(new LLMMessage
            {
                Role = "user",
                Content = "[System Automated Message]: Maximum tool call iterations reached. Synthesize your findings from the tool results above into a concise summary. Do NOT make any further tool calls."
            });

            var synthesisRequest = new LLMRequest
            {
                History = history,
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings
                    {
                        SlotId = slotId,
                        Temperature = 0.6f,
                        TopP = 0.95f,
                        TopK = 20,
                        PresencePenalty = 0.0f,
                        FrequencyPenalty = 0.0f,
                        Thinking = true,
                        ReasoningBudgetTokens = 4096,
                        MaxTokens = 8192
                    }
                }
            };

            try
            {
                var synthesisResponse = await _llmClient.GetResponseAsync(synthesisRequest, ct).ConfigureAwait(false);
                finalContent = synthesisResponse.Content ?? finalContent;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AgenticExecutor: synthesis pass failed for slot {SlotId}, returning last content", slotId);
            }
        }

        return new AgenticResult(finalContent, maxIterations, allToolResults, true, new List<CompactionSummary>());
    }

    public virtual async Task<AgenticResult> ExecuteWithHistoryAsync(
        LLMRequest request,
        Action<string, Guid> onToken,
        Action<string, Guid> onThinkingToken,
        Func<Guid, string, Task> onAssistantResponseReady,
        Action<int, List<ToolCallResult>> onIteration,
        int maxIterations = 25,
        CancellationToken ct = default,
        Dictionary<string, Func<string, CancellationToken, Task<string>>>? builtInTools = null,
        bool autoCompact = false)
    {
        if (request.History == null || request.History.Count == 0)
            throw new ArgumentException("Request history cannot be empty.", nameof(request));

        var slotId = request.ModelSettings?.Prompt?.SlotId ?? 0;
        var history = new List<LLMMessage>(request.History);
        var allToolResults = new List<ToolCallResult>();
        var finalContentBuilder = new StringBuilder();
        int consecutiveErrors = 0;
        bool lastResponseHadToolCalls = false;
        _compactionSummaries.Clear();

        for (int i = 0; i < maxIterations; i++)
        {
            _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync iteration {Iteration}/{MaxIterations} for slot {SlotId}", i + 1, maxIterations, slotId);

            var currentAssistantMessageId = Guid.NewGuid();

            var iterationRequest = new LLMRequest
            {
                History = history,
                ModelSettings = request.ModelSettings != null
                    ? request.ModelSettings with {
                        Prompt = (request.ModelSettings.Prompt ?? new PromptSettings()) with {
                            SlotId = request.ModelSettings.Prompt?.SlotId ?? slotId
                        }
                    }
                    : new ModelSettings
                    {
                        Prompt = new PromptSettings
                        {
                            SlotId = slotId,
                            Temperature = 0.6f,
                            TopP = 0.95f,
                            TopK = 20,
                            Thinking = true,
                            ReasoningBudgetTokens = 4096,
                            MaxTokens = 8192
                        }
                    }
            };

            StreamingResponse response;
            try
            {
                response = await _llmClient.StreamWithToolExtractionAsync(
                    iterationRequest,
                    onToken: token => onToken?.Invoke(token, currentAssistantMessageId),
                    onThinkingToken: token => onThinkingToken?.Invoke(token, currentAssistantMessageId),
                    ct: ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AgenticExecutor.ExecuteWithHistoryAsync: LLM request failed on iteration {Iteration}", i + 1);
                return new AgenticResult(
                    $"Error during agent execution: {ex.Message}",
                    i + 1,
                    allToolResults,
                    false,
                    new List<CompactionSummary>(_compactionSummaries));
            }

            var displayContent = response.DisplayContent ?? string.Empty;
            finalContentBuilder.Append(displayContent);

            if (onAssistantResponseReady != null)
            {
                await onAssistantResponseReady(currentAssistantMessageId, displayContent).ConfigureAwait(false);
            }

            // Detect tool call hidden in reasoning block
            if (response.ToolCalls.Count == 0 &&
                string.IsNullOrWhiteSpace(displayContent) &&
                !string.IsNullOrWhiteSpace(response.ReasoningContent))
            {
                consecutiveErrors++;
                if (consecutiveErrors >= MaxConsecutiveErrors)
                {
                    _logger.LogWarning("AgenticExecutor.ExecuteWithHistoryAsync: circuit breaker tripped after {Count} consecutive errors for slot {SlotId}", consecutiveErrors, slotId);
                    return new AgenticResult(
                        "The agent encountered consecutive formatting errors and paused. Please try rephrasing your request.",
                        i + 1,
                        allToolResults,
                        false,
                        new List<CompactionSummary>(_compactionSummaries));
                }
                _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: tool call hidden in reasoning on iteration {Iteration}, nudging model", i + 1);
                history.Add(new LLMMessage { Role = "assistant", Content = response.ReasoningContent });
                history.Add(new LLMMessage { Role = "user", Content = ReasoningHiddenNudge });
                continue;
            }

            if (response.ToolCalls.Count == 0)
            {
                consecutiveErrors = 0;
                lastResponseHadToolCalls = false;
                _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: no tool calls on iteration {Iteration}, returning final answer", i + 1);
                return new AgenticResult(finalContentBuilder.ToString(), i + 1, allToolResults, false, new List<CompactionSummary>(_compactionSummaries));
            }

            lastResponseHadToolCalls = true;

            // Execute all tool calls in parallel
            var executionTasks = response.ToolCalls.Select(async tc =>
            {
                string result;
                try
                {
                    if (tc.FunctionName == FormatErrorTool)
                    {
                        result = BuildFormatErrorMessage(tc.ArgumentsJson);
                    }
                    else if (tc.FunctionName == "unknown")
                    {
                        result = "{\"error\":\"Failed to parse tool call arguments. Ensure your JSON is valid and all backslashes/quotes are correctly escaped.\"}";
                    }
                    else if (builtInTools != null && builtInTools.TryGetValue(tc.FunctionName, out var handler))
                    {
                        result = await handler(tc.ArgumentsJson, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        result = await _mcpService.ExecuteToolAsync(tc.FunctionName, tc.ArgumentsJson, ct)
                            .ConfigureAwait(false);
                        _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: executed tool {ToolName}, result length {Len}",
                            tc.FunctionName, result?.Length ?? 0);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "AgenticExecutor.ExecuteWithHistoryAsync: tool {ToolName} failed", tc.FunctionName);
                    result = $"Error executing tool '{tc.FunctionName}': {ex.Message}";
                }
                return new ToolCallResult(tc.Id, tc.FunctionName, tc.ArgumentsJson, result ?? string.Empty);
            });

            var iterationResults = (await Task.WhenAll(executionTasks)).ToList();

            // Check for format errors to update circuit breaker
            bool hasFormatError = iterationResults.Any(tr => tr.ToolName == FormatErrorTool);
            if (hasFormatError)
            {
                consecutiveErrors++;
                if (consecutiveErrors >= MaxConsecutiveErrors)
                {
                    _logger.LogWarning("AgenticExecutor.ExecuteWithHistoryAsync: circuit breaker tripped after {Count} consecutive errors for slot {SlotId}", consecutiveErrors, slotId);
                    return new AgenticResult(
                        "The agent encountered consecutive formatting errors and paused. Please try rephrasing your request.",
                        i + 1,
                        allToolResults,
                        false,
                        new List<CompactionSummary>(_compactionSummaries));
                }
            }
            else
            {
                consecutiveErrors = 0;
            }

            // Add assistant message with raw content (preserves tool call markers for model context)
            history.Add(new LLMMessage
            {
                Role = "assistant",
                Content = response.FullContent
            });

            // Append tool results as separate tool messages for proper role alternation
            foreach (var tr in iterationResults)
            {
                var argsPreview = tr.Arguments.Length > 200 ? tr.Arguments[..200] : tr.Arguments;
                history.Add(new LLMMessage
                {
                    Role = "tool",
                    Content = $"[tool:{tr.ToolName}|args:{argsPreview}]\n{tr.Result}"
                });
            }

            // In-loop context management
            if (_contextPruner != null)
            {
                var estimatedTokens = _contextPruner.EstimateTokens(history);
                if (estimatedTokens >= _compactionThresholdTokens)
                {
                    if (autoCompact && _contextCompactor != null)
                    {
                        await TryCompactContextAsync(history, estimatedTokens, i, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var pruned = _contextPruner.Prune(history, _maxOutputChars);
                        if (pruned > 0)
                        {
                            _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: pruned {Pruned} tool output(s) at iteration {Iteration} (estimated tokens: {Tokens})",
                                pruned, i + 1, estimatedTokens);
                        }
                    }
                }
            }

            _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: received {ToolCallCount} tool call(s) on iteration {Iteration}: {ToolNames}",
                iterationResults.Count, i + 1, string.Join(", ", iterationResults.Select(tr => tr.ToolName)));

            allToolResults.AddRange(iterationResults);
            onIteration?.Invoke(i + 1, iterationResults);
        }

        _logger.LogWarning("AgenticExecutor.ExecuteWithHistoryAsync: hit max iterations ({Max}) for slot {SlotId}", maxIterations, slotId);

        // If last response had tool calls, force a synthesis pass so we return actual findings
        if (lastResponseHadToolCalls)
        {
            _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: last response had tool calls, forcing synthesis pass for slot {SlotId}", slotId);
            history.Add(new LLMMessage
            {
                Role = "user",
                Content = "[System Automated Message]: Maximum tool call iterations reached. Synthesize your findings from the tool results above into a concise summary. Do NOT make any further tool calls."
            });

            var synthesisRequest = new LLMRequest
            {
                History = history,
                ModelSettings = request.ModelSettings != null
                    ? request.ModelSettings with {
                        Prompt = (request.ModelSettings.Prompt ?? new PromptSettings()) with {
                            SlotId = request.ModelSettings.Prompt?.SlotId ?? slotId
                        }
                      }
                    : new ModelSettings
                    {
                        Prompt = new PromptSettings
                        {
                            SlotId = slotId,
                            Temperature = 0.6f,
                            TopP = 0.95f,
                            TopK = 20,
                            Thinking = true,
                            ReasoningBudgetTokens = 4096,
                            MaxTokens = 8192
                        }
                    }
            };

            try
            {
                var synthesisResponse = await _llmClient.GetResponseAsync(synthesisRequest, ct).ConfigureAwait(false);
                finalContentBuilder.Append(synthesisResponse.Content ?? string.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AgenticExecutor.ExecuteWithHistoryAsync: synthesis pass failed for slot {SlotId}, returning accumulated content", slotId);
            }
        }

        return new AgenticResult(finalContentBuilder.ToString(), maxIterations, allToolResults, true, new List<CompactionSummary>(_compactionSummaries));
    }

    async Task TryCompactContextAsync(List<LLMMessage> history, int estimatedTokens, int iteration, CancellationToken ct)
    {
        try
        {
            _logger.LogInformation(
                "AgenticExecutor: triggering context compaction at iteration {Iteration} (estimated tokens: {Tokens})",
                iteration + 1, estimatedTokens);

            var compactionResult = await _contextCompactor!.CompactAsync(history, _compactionThresholdTokens, ct)
                .ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(compactionResult.Summary) || compactionResult.RemovedIndices.Count == 0)
            {
                _logger.LogInformation(
                    "AgenticExecutor: compaction produced no result at iteration {Iteration}", iteration + 1);
                return;
            }

            // Remove compacted messages (reverse order to preserve indices)
            var sortedIndices = compactionResult.RemovedIndices.OrderByDescending(x => x).ToList();
            foreach (var idx in sortedIndices)
            {
                if (idx >= 0 && idx < history.Count)
                {
                    history.RemoveAt(idx);
                }
            }

            // Inject summary as assistant message
            history.Add(new LLMMessage
            {
                Role = "assistant",
                Content = $"[Context summary]\n{compactionResult.Summary}"
            });

            _logger.LogInformation(
                "AgenticExecutor: compaction removed {RemovedCount} messages, injected summary ({SummaryChars} chars) at iteration {Iteration}",
                compactionResult.RemovedIndices.Count, compactionResult.Summary.Length, iteration + 1);

            _compactionSummaries.Add(new CompactionSummary(compactionResult.Summary, compactionResult.RemovedIndices.Count));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "AgenticExecutor: context compaction failed at iteration {Iteration}, falling back to selective pruning",
                iteration + 1);

            if (_contextPruner != null)
            {
                var pruned = _contextPruner.Prune(history, _maxOutputChars);
                if (pruned > 0)
                {
                    _logger.LogInformation("AgenticExecutor: fallback pruning removed {Pruned} tool output(s)", pruned);
                }
            }
        }
    }

    /// <summary>
    /// Extracts tool calls from content using post-hoc regex matching on <tool_call>...</tool_call> markers.
    /// </summary>
    static List<ToolCall> ExtractToolCalls(string content)
    {
        var toolCalls = new List<ToolCall>();

        if (string.IsNullOrWhiteSpace(content))
            return toolCalls;

        // Strip fenced code blocks to prevent matching tool-call syntax in quoted/example code
        var cleaned = StripCodeFences(content);

        foreach (Match match in ToolCallRegex.Matches(cleaned))
        {
            // Group 1 = Unicode block markers, Group 2 = XML-style [] markers
            var jsonStr = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Trim();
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
            catch (JsonException)
                {
                    // Yield _format_error so the LLM gets a constructive retry message.
                    toolCalls.Add(new ToolCall(
                        $"call_{Guid.NewGuid():N}",
                        FormatErrorTool,
                        jsonStr));
                }
        }

        return toolCalls;
    }

    /// <summary>
    /// Strips markdown fenced code blocks (``` ... ```) from content.
    /// Replaces with spaces to prevent false-positive tool-call matches on quoted code.
    /// </summary>
    static string StripCodeFences(string content)
    {
        return Regex.Replace(content, @"```[\s\S]*?```", m => new string(' ', m.Value.Length));
    }

    internal static string ExtractQuestionFromArgs(string? argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson)) return "Could you clarify what you need?";

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.TryGetProperty("question", out var qProp))
                return qProp.GetString() ?? "Could you clarify what you need?";
        }
        catch
        {
            // fallback below
        }

        return "Could you clarify what you need?";
    }

    internal static string ExtractExploreQueryFromArgs(string? argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson)) return "";

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.TryGetProperty("query", out var qProp))
                return qProp.GetString() ?? "";
        }
        catch
        {
            // fallback below
        }

        return "";
    }

    static string BuildFormatErrorMessage(string rawJson)
    {
        try
        {
            JsonDocument.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            var detail = ex.Message.Length > 200 ? ex.Message.Substring(0, 200) + "..." : ex.Message;
            return $"{{\"error\":\"Invalid JSON in tool call. {detail}. Please check your escaping and quotes and try again.\"}}";
        }
        return "{\"error\":\"Invalid JSON in tool call. Please check your escaping and quotes and try again.\"}";
    }
}
