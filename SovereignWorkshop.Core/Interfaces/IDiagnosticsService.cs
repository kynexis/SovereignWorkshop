using SovereignWorkshop.Core.Models;

namespace SovereignWorkshop.Core.Interfaces;

public interface IDiagnosticsService
{
    void LogRagOperation(RagOperationDto dto);
    RagOperationDto? GetLatestRagOperation();
}
