using Mscc.GenerativeAI;

namespace SovereignWorkshopServer.Interfaces;

/// <summary>
/// Abstraction for chat clients that can count tokens using their underlying model instance.
/// </summary>
public interface IGeminiTokenCountingClient
{
    Task<int> CountTokensAsync(GenerateContentRequest request, CancellationToken cancellationToken = default);
}
