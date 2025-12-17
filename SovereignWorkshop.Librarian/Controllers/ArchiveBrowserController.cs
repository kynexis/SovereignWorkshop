using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Librarian.Data;

namespace SovereignWorkshop.Librarian.Controllers;

[ApiController]
[Route("api/archive-browser")]
public class ArchiveBrowserController : ControllerBase
{
    private readonly LibrarianDbContext _db;

    public ArchiveBrowserController(LibrarianDbContext db)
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
}