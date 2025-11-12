using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Librarian.Models;

namespace SovereignWorkshopServer.Clients
{
    public interface ILibrarianClient
    {
        Task<RetrieveResponse?> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default);
        Task<HttpResponseMessage> IntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default);
        Task<HttpResponseMessage> HealthCheckAsync(CancellationToken cancellationToken = default);
    }
}