using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Librarian.Data.Entities;

namespace SovereignWorkshop.Librarian.Services;

public interface ISessionSummaryService
{
    Task ProcessSessionSummaryAsync(SessionSummary summary, CancellationToken cancellationToken);
}
