using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Server.Data;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/archive-browser")]
public class ArchiveBrowserController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public ArchiveBrowserController(ApplicationDbContext db)
    {
        _db = db;
    }

    // GET: api/admin/archive/volumes?conversationId={id}&skip=0&take=50
    [HttpGet("volumes")]
    public async Task<IActionResult> ListVolumes([FromQuery] string? conversationId = null, int skip = 0, int take = 50)
    {
        var q = _db.ArchiveVolumes.AsQueryable();
        if (!string.IsNullOrWhiteSpace(conversationId))
            q = q.Where(v => v.ConversationId == conversationId);

        var list = await q.OrderByDescending(v => v.CreatedUtc).Skip(skip).Take(take)
            .Select(v => new { v.Id, v.ConversationId, v.CreatedUtc })
            .ToListAsync();

        return Ok(list);
    }

    // GET: api/admin/archive/volumes/{volumeId}/lines?skip=0&take=500
    [HttpGet("volumes/{volumeId:guid}/lines")]
    public async Task<IActionResult> GetVolumeLines([FromRoute] Guid volumeId, int skip = 0, int take = 500)
    {
        var lines = await _db.ArchiveLines
            .Where(l => l.VolumeId == volumeId)
            .OrderBy(l => l.Sequence)
            .Skip(skip)
            .Take(take)
            .Select(l => new { l.Sequence, l.JsonLine, l.CreatedUtc })
            .ToListAsync();

        if (!lines.Any()) return NotFound();
        return Ok(lines);
    }

    // GET: api/admin/archive/summaries?conversationId={id}&skip=0&take=50
    [HttpGet("summaries")]
    public async Task<IActionResult> ListSummaries([FromQuery] string? conversationId = null, int skip = 0, int take = 50)
    {
        var q = _db.RollingSummaries.AsQueryable();
        if (!string.IsNullOrWhiteSpace(conversationId))
            q = q.Where(s => s.ConversationId == conversationId);

        var list = await q.OrderByDescending(s => s.CreatedUtc).Skip(skip).Take(take)
            .Select(s => new { s.Id, s.ConversationId, s.CreatedUtc, s.SummaryText })
            .ToListAsync();

        return Ok(list);
    }

    // GET: api/admin/archive/summaries/{id}
    [HttpGet("summaries/{id:guid}")]
    public async Task<IActionResult> GetSummary([FromRoute] Guid id)
    {
        var entry = await _db.RollingSummaries.FindAsync(id);
        if (entry == null) return NotFound();
        return Ok(new { entry.Id, entry.ConversationId, entry.CreatedUtc, entry.SummaryText });
    }
}