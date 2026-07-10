using System.Text.Json;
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

        // Categories take precedence over toolNames if both provided
        string toolDefsJson;
        if (categories != null && categories.Any())
        {
            toolDefsJson = _toolRegistry.GetToolDefinitionsForLlamaServerByCategories(categories);
        }
        else
        {
            toolDefsJson = _toolRegistry.GetToolDefinitionsForLlamaServer(toolNames);
        }

        var hasTools = !string.IsNullOrWhiteSpace(toolDefsJson) && toolDefsJson != "[]";

        var history = new List<LLMMessage>();

        if (!string.IsNullOrWhiteSpace(systemInstruction))
        {
            history.Add(new LLMMessage
            {
                Role = "system",
                Content = systemInstruction.Trim()
            });
        }

        // Inject prior conversation history between system message and current prompt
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
                FunctionDefinitionsJson = hasTools ? toolDefsJson : null,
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

            if (response.ToolCalls == null || response.ToolCalls.Count == 0)
            {
                _logger.LogInformation("AgenticExecutor: no tool calls on iteration {Iteration}, returning final answer", i + 1);
                return new AgenticResult(finalContent, i + 1, allToolResults, false);
            }

            // Append assistant message with tool calls to history
            history.Add(new LLMMessage
            {
                Role = "assistant",
                Content = string.IsNullOrWhiteSpace(finalContent) ? string.Empty : (object)finalContent,
                ToolCalls = response.ToolCalls
            });

            _logger.LogInformation("AgenticExecutor: received {ToolCallCount} tool call(s) on iteration {Iteration}: {ToolNames}",
                    response.ToolCalls.Count, i + 1, string.Join(", ", response.ToolCalls.Select(tc => tc.FunctionName)));

            // Execute each tool call
            foreach (var tc in response.ToolCalls)
            {
                string result;
                try
                {
                    // Check built-in tools first (ask_question, explore_codebase, etc.)
                    if (builtInTools != null && builtInTools.TryGetValue(tc.FunctionName, out var handler))
                    {
                        result = await handler(tc.ArgumentsJson, ct).ConfigureAwait(false);
                        _logger.LogInformation("AgenticExecutor: built-in tool {ToolName} executed, result length {Len}",
                            tc.FunctionName, result?.Length ?? 0);
                    }
                    else
                    {
                        result = await _mcpService.ExecuteToolAsync(tc.FunctionName, tc.ArgumentsJson, ct)
                            .ConfigureAwait(false);
                        _logger.LogInformation("AgenticExecutor: executed tool {ToolName}, result length {Len}",
                            tc.FunctionName, result?.Length ?? 0);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "AgenticExecutor: tool {ToolName} failed", tc.FunctionName);
                    result = $"Error executing tool '{tc.FunctionName}': {ex.Message}";
                }

                allToolResults.Add(new ToolCallResult(tc.Id, tc.FunctionName, tc.ArgumentsJson, result ?? string.Empty));

                history.Add(new LLMMessage
                {
                    Role = "tool",
                    ToolCallId = tc.Id,
                    Content = result ?? string.Empty
                });
            }
        }

        _logger.LogWarning("AgenticExecutor: hit max iterations ({Max}) for slot {SlotId}", maxIterations, slotId);
        return new AgenticResult(finalContent, maxIterations, allToolResults, true);
    }

    public virtual async Task<AgenticResult> ExecuteWithHistoryAsync(
        LLMRequest request,
        Action<int, List<ToolCallResult>> onIteration,
        int maxIterations = 10,
        CancellationToken ct = default)
    {
        if (request.History == null || request.History.Count == 0)
            throw new ArgumentException("Request history cannot be empty.", nameof(request));

        string? systemInstruction = null;
        List<LLMMessage> previousMessages = new();
        string? userPrompt = null;

        for (int i = 0; i < request.History.Count; i++)
        {
            var msg = request.History[i];
            var role = MessageMapper.ToLlmRole(msg.Role);

            if (string.Equals(role, "system", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(systemInstruction))
            {
                systemInstruction = msg.Content?.ToString();
            }
            else if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
            {
                userPrompt = msg.Content?.ToString();
            }
            else
            {
                previousMessages.Add(msg);
            }
        }

        if (string.IsNullOrWhiteSpace(userPrompt))
            throw new ArgumentException("No user message found in request history.", nameof(request));

        var slotId = request.ModelSettings?.Prompt?.SlotId ?? 0;

        string? toolDefsJson = request.FunctionDefinitionsJson;
        var hasTools = !string.IsNullOrWhiteSpace(toolDefsJson) && toolDefsJson != "[]";

        var history = new List<LLMMessage>();

        if (!string.IsNullOrWhiteSpace(systemInstruction))
        {
            history.Add(new LLMMessage
            {
                Role = "system",
                Content = systemInstruction.Trim()
            });
        }

        if (previousMessages.Count > 0)
        {
            history.AddRange(previousMessages);
        }

        history.Add(new LLMMessage
        {
            Role = "user",
            Content = userPrompt
        });

        var allToolResults = new List<ToolCallResult>();
        string finalContent = string.Empty;

        for (int i = 0; i < maxIterations; i++)
        {
            _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync iteration {Iteration}/{MaxIterations} for slot {SlotId}", i + 1, maxIterations, slotId);

            var iterationRequest = new LLMRequest
            {
                History = history,
                FunctionDefinitionsJson = hasTools ? toolDefsJson : null,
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

            LLMResponse response;
            try
            {
                response = await _llmClient.GetResponseAsync(iterationRequest, ct).ConfigureAwait(false);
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

            finalContent = response.Content ?? string.Empty;

            if (response.ToolCalls == null || response.ToolCalls.Count == 0)
            {
                _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: no tool calls on iteration {Iteration}, returning final answer", i + 1);
                return new AgenticResult(finalContent, i + 1, allToolResults, false);
            }

            history.Add(new LLMMessage
            {
                Role = "assistant",
                Content = string.IsNullOrWhiteSpace(finalContent) ? string.Empty : (object)finalContent,
                ToolCalls = response.ToolCalls
            });

            _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: received {ToolCallCount} tool call(s) on iteration {Iteration}: {ToolNames}",
                response.ToolCalls.Count, i + 1, string.Join(", ", response.ToolCalls.Select(tc => tc.FunctionName)));

            var iterationResults = new List<ToolCallResult>();

            foreach (var tc in response.ToolCalls)
            {
                string result;
                try
                {
                    result = await _mcpService.ExecuteToolAsync(tc.FunctionName, tc.ArgumentsJson, ct)
                        .ConfigureAwait(false);
                    _logger.LogInformation("AgenticExecutor.ExecuteWithHistoryAsync: executed tool {ToolName}, result length {Len}",
                        tc.FunctionName, result?.Length ?? 0);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "AgenticExecutor.ExecuteWithHistoryAsync: tool {ToolName} failed", tc.FunctionName);
                    result = $"Error executing tool '{tc.FunctionName}': {ex.Message}";
                }

                var toolResult = new ToolCallResult(tc.Id, tc.FunctionName, tc.ArgumentsJson, result ?? string.Empty);
                iterationResults.Add(toolResult);
                allToolResults.Add(toolResult);

                history.Add(new LLMMessage
                {
                    Role = "tool",
                    ToolCallId = tc.Id,
                    Content = result ?? string.Empty
                });
            }

            onIteration?.Invoke(i + 1, iterationResults);
        }

        _logger.LogWarning("AgenticExecutor.ExecuteWithHistoryAsync: hit max iterations ({Max}) for slot {SlotId}", maxIterations, slotId);
        return new AgenticResult(finalContent, maxIterations, allToolResults, true);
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
