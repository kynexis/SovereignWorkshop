using SovereignWorkshopServer.Data.Entities;

namespace SovereignWorkshopServer.Interfaces;

public interface ICodexService
{
    Task EmbedDocumentAsync(string collectionName, string fileName, string content, int dimension = 512,
        CancellationToken ct = default);
    Task<CodexEntity> SaveAndEmbedCodexAsync(Guid sessionId, string collectionName, string fileName, string content,
        int dimension = 512, CancellationToken ct = default);
    Task<CodexEntity?> GetCodexBySessionIdAsync(Guid sessionId, CancellationToken ct = default);
    Task<List<string>> GetContextForMessageAsync(string collectionName, string message, double? minRelevanceScore, CancellationToken ct = default);
}