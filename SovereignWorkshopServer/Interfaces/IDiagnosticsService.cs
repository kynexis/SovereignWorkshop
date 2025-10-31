using SovereignWorkshopServer.Models.DTOs;

namespace SovereignWorkshopServer.Interfaces;

public interface IDiagnosticsService
{
    void LogRagOperation(RagOperationDto dto);
    RagOperationDto? GetLatestRagOperation();
}
