using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Models.DTOs;
using SovereignWorkshopServer.Models.Requests;

namespace SovereignWorkshopServer.Storage;

/// <summary>
/// EF Core implementation of IArchiveStore.
/// Stores ArchiveVolumeDto rows, ArchiveLineDto rows (one JSON line per archived message),
/// and RollingSummaryDto rows for session summaries.
/// </summary>
public class EfArchiveStore : IArchiveStore
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<EfArchiveStore> _logger;

    public EfArchiveStore(ApplicationDbContext db, ILogger<EfArchiveStore> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ArchiveVolumeInfo> CreateArchiveVolumeAsync(string? conversationId, CancellationToken cancellationToken = default)
    {
        var vol = new ArchiveVolumeDto
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            CreatedUtc = DateTime.UtcNow
        };
        _db.ArchiveVolumes.Add(vol);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogDebug("Created archive volume {VolumeId} for conversation {ConversationId}", vol.Id, conversationId);
        return new ArchiveVolumeInfo(vol.Id, vol.ConversationId, vol.CreatedUtc);
    }

    public async Task AppendToVolumeAsync(Guid volumeId, string jsonLine, CancellationToken cancellationToken = default)
    {
        var volume = await _db.ArchiveVolumes.FindAsync(new object[] { volumeId }, cancellationToken).ConfigureAwait(false);
        if (volume == null)
            throw new InvalidOperationException($"Archive volume {volumeId} not found.");

        // compute sequence number
        var seq = await _db.ArchiveLines
            .Where(l => l.VolumeId == volumeId)
            .MaxAsync(l => (int?)l.Sequence, cancellationToken).ConfigureAwait(false) ?? 0;
        seq++;

        var line = new ArchiveLineDto
        {
            Id = Guid.NewGuid(),
            VolumeId = volumeId,
            JsonLine = jsonLine,
            Sequence = seq,
            CreatedUtc = DateTime.UtcNow
        };

        _db.ArchiveLines.Add(line);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogDebug("Appended line seq={Sequence} to volume {VolumeId}", seq, volumeId);
    }

    public async Task AppendRollingSummaryAsync(string? conversationId, string summaryText, CancellationToken cancellationToken = default)
    {
        var entry = new RollingSummaryDto
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SummaryText = summaryText,
            CreatedUtc = DateTime.UtcNow
        };
        _db.RollingSummaries.Add(entry);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogDebug("Saved rolling summary for conversation {ConversationId}", conversationId);
    }
}
