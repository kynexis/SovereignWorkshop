using Mscc.GenerativeAI;

namespace SovereignWorkshop.Adapters.Interfaces;

/// <summary>
/// Abstraction for clients that can produce an accurate token count for a vendor-specific
/// model request. The concrete implementation may delegate to vendor SDK helpers (e.g., GoogleTokenCounter).
/// </summary>
public interface ITokenCountingClient
{
    /// <summary>
    /// Count tokens for a vendor GenerateContentRequest.
    /// This method intentionally uses the vendor request type so adapters can provide accurate counts;
    /// callers that want vendor-agnostic behavior should use ILLMClient.CountTokensForMessagesAsync instead.
    /// </summary>
    Task<int> CountTokensAsync(GenerateContentRequest request, CancellationToken cancellationToken = default);
}