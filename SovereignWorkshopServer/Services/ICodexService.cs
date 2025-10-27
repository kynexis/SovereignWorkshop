using SovereignWorkshopServer.Data.Entities;

namespace SovereignWorkshopServer.Services;

public interface ICodexService
{
    Task<CodexEntity> SaveAndEmbedCodexAsync(Guid sessionId, string fileName, string content, CancellationToken ct = default);
    Task<CodexEntity?> GetCodexBySessionIdAsync(Guid sessionId, CancellationToken ct = default);
    Task<List<string>> GetContextForMessageAsync(Guid sessionId, string message, double? minRelevanceScore, CancellationToken ct = default);
}