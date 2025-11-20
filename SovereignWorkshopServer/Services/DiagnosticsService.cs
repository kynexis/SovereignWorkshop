using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models;
using SovereignWorkshop.Core.Models.RAG;
using SovereignWorkshopServer.Interfaces;

namespace SovereignWorkshopServer.Services;

public class DiagnosticsService : IDiagnosticsService
{
    private RagOperationDto? _latestRagOperation;

    public RagOperationDto? GetLatestRagOperation()
    {
        return _latestRagOperation;
    }

    public void LogRagOperation(RagOperationDto dto)
    {
        _latestRagOperation = dto;
    }
}
