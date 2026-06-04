using SovereignWorkshop.Core.Models.Librarian;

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
    }
}