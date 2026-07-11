using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Services.MCP;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Services.Agentic;

public record AgenticResult(
    string Content,
    int Iterations,
    List<ToolCallResult> ToolResults,
    bool HitMaxIterations);

public record ToolCallResult(
    string ToolCallId,
    string ToolName,
    string Arguments,
    string Result);

public class AgenticExecutor
{
    readonly ILLMClient _llmClient;
    readonly IMcpService _mcpService;
    readonly IToolRegistryService _toolRegistry;
    readonly ILogger<AgenticExecutor> _logger;

    // Hermes-format tool call markers — support both Unicode block and XML-style [] brackets
    static readonly string ToolOpen = new(new[] { '\u2591', '{' });
    static readonly string ToolClose = new(new[] { '}', '\u2591' });
    static readonly Regex ToolCallRegex = new(
        @"(?:[\u2581\u2591]\{(.*?)\}[\u2581\u2591]|<tool_call>(.*?)</tool_call>)",
        RegexOptions.Singleline | RegexOptions.Compiled);

    public AgenticExecutor(
        ILLMClient llmClient,
        IMcpService mcpService,
        IToolRegistryService toolRegistry,
        ILogger<AgenticExecutor> logger)
    {
        _llmClient = llmClient;
        _mcpService = mcpService;
        _toolRegistry = toolRegistry;
        _logger = logger;
    }

    public virtual async Task<AgenticResult> ExecuteAsync(
        string prompt,
        string? systemInstruction,
        int slotId,
        IEnumerable<string>? categories = null,
        string[]? toolNames = null,
        int maxIterations = 10,
        CancellationToken ct = default,
        Dictionary<string, Func<string, CancellationToken, Task<string>>>? builtInTools = null,
        List<LLMMessage>? previousMessages = null)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt cannot be empty.", nameof(prompt));

        // Inject structured tool definitions into the system prompt when categories are provided
        var effectiveSystem = systemInstruction;
        if (categories != null)
        {
            var catList = categories.ToList();
            if (catList.Count > 0)
            {
                var toolDefs = _toolRegistry.GetToolDefinitionsForHermesPrompt(catList);
                if (!string.IsNullOrWhiteSpace(toolDefs))
                {
                    effectiveSystem = string.IsNullOrWhiteSpace(systemInstruction)
                        ? toolDefs.Trim()
                        : toolDefs.Trim() + "\n\n" + systemInstruction.Trim();
                }
            }
        }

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
                        MaxTokens = 4096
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
                    false);
            }

            finalContent = response.Content ?? string.Empty;

            // Post-hoc tool call extraction from content
            var toolCalls = ExtractToolCalls(finalContent);

            if (toolCalls.Count == 0)
            {
                _logger.LogInformation("AgenticExecutor: no tool calls on iteration {Iteration}, returning final answer", i + 1);
                return new AgenticResult(finalContent, i + 1, allToolResults, false);
            }

            // Execute all tool calls in parallel
            var executionTasks = toolCalls.Select(async tc =>
            {
                string result;
                try
                {
                    if (tc.FunctionName == "unknown")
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

            // Add assistant message with raw content (preserves tool call markers for model context)
            history.Add(new LLMMessage
            {
                Role = "assistant",
                Content = finalContent
            });

            // Append tool results as separate tool messages for proper role alternation
            foreach (var tr in iterationResults)
            {
                history.Add(new LLMMessage
                {
                    Role = "tool",
                    Content = tr.Result
                });
            }

            _logger.LogInformation("AgenticExecutor: received {ToolCallCount} tool call(s) on iteration {Iteration}: {ToolNames}",
                toolCalls.Count, i + 1, string.Join(", ", toolCalls.Select(tc => tc.FunctionName)));
        }

        _logger.LogWarning("AgenticExecutor: hit max iterations ({Max}) for slot {SlotId}", maxIterations, slotId);
        return new AgenticResult(finalContent, maxIterations, allToolResults, true);
    }

    public virtual async Task<AgenticResult> ExecuteWithHistoryAsync(
        LLMRequest request,
        Action<string, Guid> onToken,
        Action<string, Guid> onThinkingToken,
        Func<Guid, string, Task> onAssistantResponseReady,
        Action<int, List<ToolCallResult>> onIteration,
        int maxIterations = 10,
        CancellationToken ct = default)
    {
        if (request.History == null || request.History.Count == 0)
            throw new ArgumentException("Request history cannot be empty.", nameof(request));

        var slotId = request.ModelSettings?.Prompt?.SlotId ?? 0;
        var history = new List<LLMMessage>(request.History);
        var allToolResults = new List<ToolCallResult>();
        var finalContentBuilder = new StringBuilder();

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
                            MaxTokens = 4096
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
                    false);
            }

            var displayContent = response.DisplayContent ?? string.Empty;
            finalContentBuilder.Append(displayContent);

            if (onAssistantResponseReady != null)
            {
                await onAssistantResponseReady(currentAssistantMessageId, displayContent).ConfigureAwait(false);
            }

            if (response.ToolCalls.Count == 0)
            {
                _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: no tool calls on iteration {Iteration}, returning final answer", i + 1);
                return new AgenticResult(finalContentBuilder.ToString(), i + 1, allToolResults, false);
            }

            // Execute all tool calls in parallel
            var executionTasks = response.ToolCalls.Select(async tc =>
            {
                string result;
                try
                {
                    if (tc.FunctionName == "unknown")
                    {
                        result = "{\"error\":\"Failed to parse tool call arguments. Ensure your JSON is valid and all backslashes/quotes are correctly escaped.\"}";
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

            // Add assistant message with raw content (preserves tool call markers for model context)
            history.Add(new LLMMessage
            {
                Role = "assistant",
                Content = response.FullContent
            });

            // Append tool results as separate tool messages for proper role alternation
            foreach (var tr in iterationResults)
            {
                history.Add(new LLMMessage
                {
                    Role = "tool",
                    Content = tr.Result
                });
            }

            _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: received {ToolCallCount} tool call(s) on iteration {Iteration}: {ToolNames}",
                iterationResults.Count, i + 1, string.Join(", ", iterationResults.Select(tr => tr.ToolName)));

            allToolResults.AddRange(iterationResults);
            onIteration?.Invoke(i + 1, iterationResults);
        }

        _logger.LogWarning("AgenticExecutor.ExecuteWithHistoryAsync: hit max iterations ({Max}) for slot {SlotId}", maxIterations, slotId);
        return new AgenticResult(finalContentBuilder.ToString(), maxIterations, allToolResults, true);
    }

    /// <summary>
    /// Extracts tool calls from content using post-hoc regex matching on <tool_call>...</tool_call> markers.
    /// </summary>
    static List<ToolCall> ExtractToolCalls(string content)
    {
        var toolCalls = new List<ToolCall>();

        if (string.IsNullOrWhiteSpace(content))
            return toolCalls;

        foreach (Match match in ToolCallRegex.Matches(content))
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
                    // Skip malformed JSON — treat as prose, not a tool call.
                    // Prevents cascade of "unknown" tool errors that force LLM retries.
                }
        }

        return toolCalls;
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
}
