using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;

namespace SovereignWorkshopServer.Services;

public class ContextSynthesizer : IContextSynthesizer
{
    private readonly ILLMClient _clientAdapter;
    private readonly Kernel _kernel;
    private readonly ILogger<ContextSynthesizer> _logger;

    public ContextSynthesizer(ILLMClient clientAdapter, Kernel kernel, ILogger<ContextSynthesizer> logger)
    {
        _clientAdapter = clientAdapter ?? throw new ArgumentNullException(nameof(clientAdapter));
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<string> ProcessAndInjectContextAsync(List<string> rawContextChunks, string userQuery,
        IReadOnlyList<ServerMessage> currentConversation, ModelSettings? modelSettings = null, CancellationToken ct = default)
    {
        if (rawContextChunks == null || !rawContextChunks.Any()) return string.Empty;

        const string goal = """
                            Given a user's query and a list of retrieved context chunks, your goal is to create a single, concise, and relevant context block to help answer the query.
                            You must first synthesize the chunks into a coherent narrative, then condense the result to be under 1500 tokens, and finally format it as a single block of text.
                            """;

        var synthSettings = modelSettings?.ContextSynthesis;
        var synthTemperature = synthSettings?.Temperature ?? 0.15f;
        var synthMaxTokens = synthSettings?.MaxOutputTokens ?? 1500;
        var preferKernel = synthSettings?.PreferKernel ?? true;
        var injectedTokenBudget = synthSettings?.InjectedContextTokenBudget;

        try
        {
            _logger.LogDebug("ContextSynthesizer: invoking kernel chat completion with FunctionChoiceBehavior.Auto()");

            IChatCompletionService? chatService = null;
            try
            {
                if (preferKernel)
                {
                    chatService = _kernel.GetRequiredService<IChatCompletionService>();
                }
            }
            catch (Exception svcEx)
            {
                _logger.LogDebug(svcEx, "ContextSynthesizer: Kernel IChatCompletionService not available; falling back to ILLMClient.");
            }

            // Build a recentExchange in the same way as current code
            string recentExchange = string.Empty;
            try
            {
                var prior = currentConversation?
                    .Where(m => !string.Equals(m.SemanticRole, "system", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (prior != null && prior.Count > 0)
                {
                    int lastAssistantIndex = -1;
                    for (int i = prior.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(prior[i].SemanticRole, "assistant", StringComparison.OrdinalIgnoreCase))
                        {
                            lastAssistantIndex = i;
                            break;
                        }
                    }

                    if (lastAssistantIndex >= 0)
                    {
                        int userBeforeIndex = -1;
                        for (int j = lastAssistantIndex - 1; j >= 0; j--)
                        {
                            if (string.Equals(prior[j].SemanticRole, "user", StringComparison.OrdinalIgnoreCase))
                            {
                                userBeforeIndex = j;
                                break;
                            }
                        }

                        var assistantText = string.Join(" ", prior[lastAssistantIndex].Contents.Select(c => c.Text));
                        var userBeforeText = userBeforeIndex >= 0 ? string.Join(" ", prior[userBeforeIndex].Contents.Select(c => c.Text)) : string.Empty;
                        recentExchange = $"Recent exchange (for tone/context):\nUser: {userBeforeText}\nAssistant: {assistantText}";
                    }
                }
            }
            catch
            {
                recentExchange = string.Empty;
            }

            if (chatService != null)
            {
                var history = new ChatHistory();
                history.AddMessage(AuthorRole.System, goal);

                var userPayload = Services.Plugins.ContextProcessingPlugin.SynthesizeContext(userQuery, rawContextChunks);
                if (!string.IsNullOrWhiteSpace(recentExchange))
                {
                    userPayload += "\n\n" + recentExchange;
                }
                history.AddMessage(AuthorRole.User, userPayload);

                var execSettings = new OpenAIPromptExecutionSettings
                {
                    FunctionChoiceBehavior = FunctionChoiceBehavior.Auto()
                };

                try
                {
                    execSettings.MaxTokens = synthMaxTokens;
                    execSettings.Temperature = synthTemperature;
                }
                catch
                {
                    // ignore if provider doesn't support setters
                }

                var result = await chatService.GetChatMessageContentAsync(history, execSettings, _kernel, ct).ConfigureAwait(false);
                var processedContent = result?.Content ?? string.Empty;

                if (string.IsNullOrWhiteSpace(processedContent))
                {
                    _logger.LogWarning("ContextSynthesizer: kernel returned empty content; falling back to concatenation.");
                    return $"--- Retrieved Context ---\n{string.Join("\n---\n", rawContextChunks)}\n--- End Context ---";
                }

                if (injectedTokenBudget.HasValue)
                {
                    var maxChars = injectedTokenBudget.Value * 4;
                    if (processedContent.Length > maxChars)
                    {
                        processedContent = processedContent.Substring(0, Math.Max(0, maxChars));
                        _logger.LogInformation("ContextSynthesizer: truncated synthesized context to injected token budget ({Budget} tokens approx).", injectedTokenBudget.Value);
                    }
                }

                return processedContent;
            }

            // Fallback to ILLMClient
            _logger.LogDebug("ContextSynthesizer: falling back to ILLMClient for synthesis.");
            var userPayloadFallback = $"Context: {string.Join("\n---\n", rawContextChunks)}\n\nUser Query: {userQuery}";
            if (!string.IsNullOrWhiteSpace(recentExchange))
            {
                userPayloadFallback += "\n\n" + recentExchange;
            }

            var historyFallback = new List<LLMMessage>
            {
                new LLMMessage { Role = "system", Content = goal },
                new LLMMessage { Role = "user", Content = userPayloadFallback }
            };

            var llmRequest = new LLMRequest
            {
                History = historyFallback,
                ModelSettings = new ModelSettings
                {
                    Prompt = new PromptSettings
                    {
                        Temperature = synthTemperature,
                        MaxTokens = synthMaxTokens
                    }
                }
            };

            var llmResult = await _clientAdapter.GetResponseAsync(llmRequest, ct).ConfigureAwait(false);
            var processedContentFallback = llmResult?.Content ?? string.Empty;

            if (string.IsNullOrWhiteSpace(processedContentFallback))
            {
                _logger.LogWarning("ContextSynthesizer: ILLMClient returned empty content; falling back to concatenation.");
                return $"--- Retrieved Context ---\n{string.Join("\n---\n", rawContextChunks)}\n--- End Context ---";
            }

            if (injectedTokenBudget.HasValue)
            {
                var maxChars = injectedTokenBudget.Value * 4;
                if (processedContentFallback.Length > maxChars)
                {
                    processedContentFallback = processedContentFallback.Substring(0, Math.Max(0, maxChars));
                    _logger.LogInformation("ContextSynthesizer: truncated synthesized context to injected token budget ({Budget} tokens approx).", injectedTokenBudget.Value);
                }
            }

            return processedContentFallback;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("ContextSynthesizer cancelled.");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ContextSynthesizer: synthesis failed; returning concatenated context fallback.");
            return $"--- Retrieved Context ---\n{string.Join("\n---\n", rawContextChunks)}\n--- End Context ---";
        }
    }
}