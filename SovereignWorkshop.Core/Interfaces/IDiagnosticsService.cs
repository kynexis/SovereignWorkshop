using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.RAG;

namespace SovereignWorkshop.Core.Interfaces;

public interface IDiagnosticsService
{
    void LogRagOperation(RagOperationDto dto);
    RagOperationDto? GetLatestRagOperation();
}
