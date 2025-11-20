using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshop.Weaver
{
    public interface IContextSynthesizer
    {
        /// <summary>
        /// Produces a single synthesized context block from retrieved raw context chunks and the user query.
        /// Implementations may call the Librarian via ILibrarianClient when available.
        /// </summary>
        Task<string> ProcessAndInjectContextAsync(
            List<string> rawContextChunks,
            string userQuery,
            IReadOnlyList<ServerMessage> currentConversation,
            ModelSettings? modelSettings = null,
            CancellationToken ct = default);
    }
}