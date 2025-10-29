using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace SovereignWorkshopServer.Services
{
    public class SKLLMClientAdapter : ILLMClient
    {
        private readonly Kernel _kernel;
        private readonly ILogger<SKLLMClientAdapter> _logger;

        public SKLLMClientAdapter(Kernel kernel, ILogger<SKLLMClientAdapter> logger)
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
                var role = message.Role == "model" ? AuthorRole.Assistant : AuthorRole.User;
                history.AddMessage(role, message.Content);
            }

            var result = await chatService.GetChatMessageContentAsync(history, null, _kernel, cancellationToken);

            return new LLMResponse { Content = result.Content };
        }

        public Task<int> CountTokensForMessagesAsync(IEnumerable<GhostChatMessageDto> messages, string? conversationId, CancellationToken cancellationToken = default)
        {
            if (messages == null) return Task.FromResult(0);

            // Fallback for non-Gemini models: use a character-based heuristic.
            // This is a common and effective approximation.
            var totalChars = messages.SelectMany(m => m.Contents).Sum(p => p.Text?.Length ?? 0);
            var estimatedTokens = (int)Math.Ceiling(totalChars / 4.0);
            
            _logger.LogDebug("SKLLMClientAdapter: Estimated token count using heuristic: {EstimatedTokens}", estimatedTokens);

            return Task.FromResult(estimatedTokens);
        }
    }
}
