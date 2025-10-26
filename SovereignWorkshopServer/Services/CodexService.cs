using Microsoft.EntityFrameworkCore;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Data.Entities;

namespace SovereignWorkshopServer.Services;

public class CodexService : ICodexService
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<CodexService> _logger;

    public CodexService(ApplicationDbContext db, ILogger<CodexService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<CodexEntity> SaveCodexAsync(Guid sessionId, string fileName, string content, CancellationToken ct = default)
    {
        var existingCodex = await _db.Codexes.FirstOrDefaultAsync(c => c.SessionId == sessionId, ct);

        if (existingCodex != null)
        {
            existingCodex.FileName = fileName;
            existingCodex.OriginalContent = content;
            existingCodex.UpdatedUtc = DateTime.UtcNow;
            _db.Codexes.Update(existingCodex);
            _logger.LogInformation("Updated existing codex for session {SessionId}", sessionId);
        }
        else
        {
            var newCodex = new CodexEntity
            {
                Id = Guid.NewGuid(),
                SessionId = sessionId,
                FileName = fileName,
                OriginalContent = content,
                ImportedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            _db.Codexes.Add(newCodex);
            _logger.LogInformation("Created new codex for session {SessionId}", sessionId);
        }

        await _db.SaveChangesAsync(ct);
        return await _db.Codexes.FirstAsync(c => c.SessionId == sessionId, ct);
    }

    public async Task<CodexEntity?> GetCodexBySessionIdAsync(Guid sessionId, CancellationToken ct = default)
    {
        return await _db.Codexes.FirstOrDefaultAsync(c => c.SessionId == sessionId, ct);
    }
}
