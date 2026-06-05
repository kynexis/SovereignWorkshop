using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Core.Clients
{
    public interface ILibrarianClient
    {
        Task<RetrieveResponse?> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default);
        Task<HttpResponseMessage> IntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default);
        Task<HttpResponseMessage> HealthCheckAsync(CancellationToken cancellationToken = default);

        Task<List<CollectionInfoDto>> ListCollectionsAsync(CancellationToken cancellationToken = default);

        // Request the Librarian service to run a bulk embed for the named collection (admin endpoint proxy).
        Task<HttpResponseMessage> TriggerEmbedCollectionAsync(string collectionName,
            CancellationToken cancellationToken = default);
        
        Task<HttpResponseMessage> IntakeSessionSummaryAsync(SessionSummaryIntakeRequest request, CancellationToken cancellationToken = default);

        Task<HttpResponseMessage> DeleteSessionCollectionAsync(string sessionId, CancellationToken cancellationToken = default);

        // Store an archive volume in Librarian DB with Pending=true; triggers background session summarization.
        Task<HttpResponseMessage> IntakeArchiveVolumeAsync(ArchiveVolumeDto volume, CancellationToken cancellationToken = default);

        // Get all ServerMessageIds already archived for a conversation (for idempotency).
        Task<List<Guid>> GetArchivedMessageIdsAsync(string conversationId, CancellationToken cancellationToken = default);
    }
}