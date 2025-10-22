using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Utils.BackgroundQueue;

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MonitoringController : ControllerBase
{
    private readonly IBackgroundTaskQueue _queue;
    private readonly ApplicationDbContext _db;

    public MonitoringController(IBackgroundTaskQueue queue, ApplicationDbContext db)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    // GET /api/monitoring/queue
    [HttpGet("queue")]
    public async Task<IActionResult> GetQueueStatus()
    {
        var queued = _queue.GetQueuedCount();

        // quick DB stats (non-blocking counts)
        var sessionsCount = await _db.Sessions.CountAsync().ConfigureAwait(false);
        var messagesCount = await _db.Messages.CountAsync().ConfigureAwait(false);
        var partsCount = await _db.MessageParts.CountAsync().ConfigureAwait(false);

        // recent errors from the background queue (most recent first)
        IEnumerable<string> recentErrors = Enumerable.Empty<string>();
        try
        {
            recentErrors = _queue.GetRecentErrors();
        }
        catch
        {
            // ignore if the queue doesn't support errors for some reason
        }

        return Ok(new
        {
            queued,
            sessions = sessionsCount,
            messages = messagesCount,
            messageParts = partsCount,
            recentErrors = recentErrors
        });
    }

    // POST /api/monitoring/clear-errors
    [HttpPost("clear-errors")]
    public IActionResult ClearRecentErrors()
    {
        try
        {
            _queue.ClearRecentErrors();
            return NoContent();
        }
        catch (Exception ex)
        {
            // If clearing fails (should be rare), return 500 so operator knows.
            return StatusCode(500, new { error = "Failed to clear recent errors", details = ex.Message });
        }
    }
}