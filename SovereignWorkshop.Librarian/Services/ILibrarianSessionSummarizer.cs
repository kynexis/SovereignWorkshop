using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Librarian.Services;

public interface ILibrarianSessionSummarizer
{
    Task<string?> SummarizeVolumeAsync(ArchiveVolumeDto volume, CancellationToken cancellationToken = default);
}
