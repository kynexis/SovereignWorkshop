using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Services;

public class DiagnosticsService : IDiagnosticsService
{
    private RagOperationDetails? _latestRagOperation;

    public RagOperationDetails? GetLatestRagOperation()
    {
        return _latestRagOperation;
    }

    public void LogRagOperation(RagOperationDetails details)
    {
        _latestRagOperation = details;
    }
}
