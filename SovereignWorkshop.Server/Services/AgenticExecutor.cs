using System.Text.Json;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Server.Services;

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

// Phase 7 Ready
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
        string[]? toolNames = null,
        int maxIterations = 10,
        CancellationToken ct = default,
        string? sessionId = null,
        Func<string, Task<string>>? askQuestionCallback = null)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt cannot be empty.", nameof(prompt));

        var toolDefsJson = _toolRegistry.GetToolDefinitionsForLlamaServer(toolNames);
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

        history.Add(new LLMMessage
        {
            Role = "user",
            Content = prompt
        });

        var allToolResults = new List<ToolCallResult>();
        string finalContent = string.Empty;

        for (int i = 0; i < maxIterations; i++)
        {
            _logger.LogDebug("AgenticExecutor iteration {Iteration} for slot {SlotId}", i + 1, slotId);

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
                _logger.LogDebug("AgenticExecutor: no tool calls on iteration {Iteration}, returning final answer", i + 1);
                return new AgenticResult(finalContent, i + 1, allToolResults, false);
            }

            // Append assistant message with tool calls to history
            history.Add(new LLMMessage
            {
                Role = "assistant",
                Content = string.IsNullOrWhiteSpace(finalContent) ? string.Empty : (object)finalContent,
                ToolCalls = response.ToolCalls
            });

            // Execute each tool call
            foreach (var tc in response.ToolCalls)
            {
                string result;
                try
                {
                    // Intercept ask_question - route through callback instead of MCP
                    if (tc.FunctionName == "ask_question" && askQuestionCallback != null && !string.IsNullOrEmpty(sessionId))
                    {
                        var question = ExtractQuestionFromArgs(tc.ArgumentsJson);
                        var answer = await askQuestionCallback(question).ConfigureAwait(false);
                        result = JsonSerializer.Serialize(new { answer });
                        _logger.LogDebug("AgenticExecutor: ask_question answered for session {SessionId}", sessionId);
                    }
                    else
                    {
                        result = await _mcpService.ExecuteToolAsync(tc.FunctionName, tc.ArgumentsJson, ct)
                            .ConfigureAwait(false);
                        _logger.LogDebug("AgenticExecutor: executed tool {ToolName}, result length {Len}",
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

    static string ExtractQuestionFromArgs(string? argsJson)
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
}
