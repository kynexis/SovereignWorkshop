using System.Collections.Generic;
using System.Threading.Tasks;
using SovereignWorkshop.Librarian.Models;

namespace SovereignWorkshop.Librarian.Services
{
    public interface ILibrarianService
    {
        Task<RetrieveResponse> RetrieveAsync(RetrieveRequest request, CancellationToken cancellationToken = default);
        Task EnqueueIntakeAsync(IntakeRequest request, CancellationToken cancellationToken = default);
        Task ProcessQueueAsync(CancellationToken cancellationToken);
    }
}