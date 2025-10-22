using MEA = Microsoft.Extensions.AI;

namespace SovereignWorkshopServer.Interfaces.Gemini
{
    /// <summary>
    /// Abstraction for chat clients that can count tokens using their underlying model instance.
    /// Implementations should ensure the counting uses the same model/request framing used for generation.
    /// </summary>
    public interface ITokenCountingChatClient
    {
        Task<int> CountTokensForTextAsync(string text, MEA.ChatOptions? options = null, CancellationToken cancellationToken = default);
        Task<int> CountTokensForMessagesAsync(IEnumerable<MEA.ChatMessage> messages, MEA.ChatOptions? options = null, CancellationToken cancellationToken = default);
    }
}
