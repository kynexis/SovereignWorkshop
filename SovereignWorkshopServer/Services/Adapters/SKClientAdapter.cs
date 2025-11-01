using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;
using SovereignWorkshopServer.Models.Responses;

namespace SovereignWorkshopServer.Services.Adapters;

public class SKClientAdapter : ILLMClient
{
    private readonly Kernel _kernel;
    private readonly ILogger<SKClientAdapter> _logger;

    public SKClientAdapter(Kernel kernel, ILogger<SKClientAdapter> logger)
    {
        _kernel = kernel;
        _logger = logger;
    }

    public async Task<LLMResponse> GetResponseAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        var chatService = _kernel.GetRequiredService<IChatCompletionService>();
        var history = new ChatHistory();

        foreach (var message in request.History)
        {
            // Preserve system/developer/assistant/user semantics when building SK ChatHistory.
            var lowerRole = (message.Role ?? string.Empty).ToLowerInvariant();
            var role = lowerRole switch
            {
                "user" => AuthorRole.User,
                "assistant" or "model" => AuthorRole.Assistant,
                "system" => AuthorRole.System,
                "developer" => AuthorRole.Developer,
                "tool" => AuthorRole.Tool,
                _ => AuthorRole.User
            };
            history.AddMessage(role, message.Content);
        }

        _logger.LogDebug("SKClientAdapter: Sending ChatHistory with {Count} messages. History snapshot: {@History}",
            request.History.Count, request.History);


        var result = await chatService.GetChatMessageContentAsync(history, null, _kernel, cancellationToken);

        return new LLMResponse { Content = result.Content };
    }

    public Task<int> CountTokensForMessagesAsync(IEnumerable<ServerMessage> messages, string? conversationId,
        CancellationToken cancellationToken = default)
    {
        if (messages == null) return Task.FromResult(0);

        // Fallback for non-Gemini models: use a character-based heuristic.
        // This is a common and effective approximation.
        var totalChars = messages.SelectMany(m => m.Contents).Sum(p => p.Text?.Length ?? 0);
        var estimatedTokens = (int)Math.Ceiling(totalChars / 4.0);

        _logger.LogDebug("SKClientAdapter: Estimated token count using heuristic: {EstimatedTokens}",
            estimatedTokens);

        return Task.FromResult(estimatedTokens);
    }
}