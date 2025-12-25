using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;

namespace SovereignWorkshop.Weaver.Api.Interfaces
{
    public interface IContextSynthesizer
    {
        /// <summary>
        /// Produces a single synthesized context block from retrieved raw context chunks and the user query.
        /// Implementations may call the Librarian via ILibrarianClient when available.
        /// </summary>
        Task<string> ProcessAndInjectContextAsync(
            List<string> rawContextChunks,
            IEnumerable<string> attachmentDescriptions,
            string userQuery,
            IReadOnlyList<ServerMessage> currentConversation,
            Guid sessionId,
            List<string> linkedCollectionNames,
            ModelSettings? modelSettings = null,
            CancellationToken ct = default);
    }
}