using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Models.Librarian;

namespace SovereignWorkshop.Librarian.Services
{
    public interface ILibrarianService
    {
        Task<RetrieveResponse> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default);
        Task EnqueueIntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default);
        Task ProcessQueueAsync(CancellationToken cancellationToken);

        // rechunk a revelation item
        Task RechunkRevelationAsync(Guid revelationItemId, CancellationToken cancellationToken = default);

        // Bulk-embed all chunks in a collection (paged, batched).
        Task BatchEmbedCollectionAsync(string collectionName, CancellationToken cancellationToken = default);

        // Diagnostics: return a snapshot of recent intake decisions for health/tuning
        List<string> GetRecentIntakeDecisions();
        
        // Evaluate Layer1 logic for a list of created RevelationItem IDs after their chunks have been embedded.
        Task EvaluateLayer1ForRevelationsAsync(IEnumerable<Guid> revelationIds, string? collectionName, CancellationToken cancellationToken = default);
    }
}