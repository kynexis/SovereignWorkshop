using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Services;

public interface IDiagnosticsService
{
    void LogRagOperation(RagOperationDetails details);
    RagOperationDetails? GetLatestRagOperation();
}
