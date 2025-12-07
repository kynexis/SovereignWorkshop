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

        // Request the Librarian service to process a persisted archive volume (created by the Chat/Weaver host).
        // The Librarian will be responsible for reading the volume (or receiving it via bridge) and running
        // the same batch/weaver/intake processing the MigrationController uses.
        Task<HttpResponseMessage> ProcessVolumeAsync(Guid volumeId, CancellationToken cancellationToken = default);
    }
}