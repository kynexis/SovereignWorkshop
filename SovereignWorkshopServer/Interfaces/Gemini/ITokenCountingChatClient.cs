using Mscc.GenerativeAI;

namespace SovereignWorkshopServer.Interfaces.Gemini;

/// <summary>
/// Abstraction for chat clients that can count tokens using their underlying model instance.
/// </summary>
public interface ITokenCountingChatClient
{
    Task<int> CountTokensAsync(GenerateContentRequest request, CancellationToken cancellationToken = default);
}
