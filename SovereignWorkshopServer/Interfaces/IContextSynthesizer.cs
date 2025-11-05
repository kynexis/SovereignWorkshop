using SovereignWorkshopServer.Models.Domain;
using SovereignWorkshopServer.Models.Requests;

namespace SovereignWorkshopServer.Interfaces;

public interface IContextSynthesizer
{
    /// <summary>
    /// Processes a set of raw context chunks and synthesizes them into a single block of text
    /// that is concise and relevant, suitable for use in answering a query.
    /// </summary>
    /// <param name="rawContextChunks">A list of raw context chunks to process and synthesize.</param>
    /// <param name="userQuery">The user's query to which the synthesized context should be relevant.</param>
    /// <param name="currentConversation">The current conversation context, including relevant past messages.</param>
    /// <param name="modelSettings">Optional model settings that influence how the context is synthesized.</param>
    /// <param name="ct">A cancellation token for managing task cancellation.</param>
    /// <returns>A synthesized and formatted block of text based on the provided raw context chunks and user query.</returns>
    Task<string> ProcessAndInjectContextAsync(
        List<string> rawContextChunks,
        string userQuery,
        IReadOnlyList<ServerMessage> currentConversation,
        ModelSettings? modelSettings = null,
        CancellationToken ct = default);
}