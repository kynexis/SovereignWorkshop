using SovereignWorkshopServer.Interfaces;
using SovereignWorkshopServer.Models.DTOs;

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
