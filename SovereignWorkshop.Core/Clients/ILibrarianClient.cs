using SovereignWorkshop.Core.Models.Librarian;

namespace SovereignWorkshop.Core.Clients
{
    public interface ILibrarianClient
    {
        Task<RetrieveResponse?> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default);
        Task<HttpResponseMessage> IntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default);
        Task<HttpResponseMessage> HealthCheckAsync(CancellationToken cancellationToken = default);
        Task<List<CollectionInfoDto>> ListCollectionsAsync(CancellationToken cancellationToken = default);
    }
}