using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Core.Interfaces;

public interface ICommitPlanHandler
{
    Task<DraftPlanResult> DraftPlanAsync(IEnumerable<ServerMessage>? conversationHistory, CancellationToken ct = default);
}
