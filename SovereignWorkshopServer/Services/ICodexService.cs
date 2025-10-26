using SovereignWorkshopServer.Data.Entities;

namespace SovereignWorkshopServer.Services;

public interface ICodexService
{
    Task<CodexEntity> SaveCodexAsync(Guid sessionId, string fileName, string content, CancellationToken ct = default);
    Task<CodexEntity?> GetCodexBySessionIdAsync(Guid sessionId, CancellationToken ct = default);
}
