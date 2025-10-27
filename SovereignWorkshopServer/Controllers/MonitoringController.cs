using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshopServer.Data;
using SovereignWorkshopServer.Utils.BackgroundQueue;
using Microsoft.Extensions.Hosting;
using Microsoft.SemanticKernel.Memory;
using SovereignWorkshopServer.Services.Chroma;

# pragma warning disable SKEXP0001

namespace SovereignWorkshopServer.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MonitoringController : ControllerBase
{
    private readonly IBackgroundTaskQueue _queue;
    private readonly ApplicationDbContext _db;
            private readonly IHostEnvironment _env;
            private readonly IMemoryStore _memoryStore;
            
            public MonitoringController(IBackgroundTaskQueue queue, ApplicationDbContext db, IHostEnvironment env, IMemoryStore memoryStore)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _db = db ?? throw new ArgumentNullException(nameof(db));
                _env = env ?? throw new ArgumentNullException(nameof(env));
                _memoryStore = memoryStore ?? throw new ArgumentNullException(nameof(memoryStore));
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
    
    // GET /api/monitoring/chroma-collections
    // Development-only endpoint to inspect cached Chroma collection map and (optionally) live Chroma collections.
    [HttpGet("chroma-collections")]
    public async Task<IActionResult> GetChromaCollections([FromQuery] bool refreshFromChroma = false, CancellationToken ct = default)
    {
        // Only allow in Development to avoid exposing internal diagnostics in prod.
        if (!_env.IsDevelopment())
        {
            return NotFound();
        }

        var result = new
        {
            Cached = (object?)null,
            Live = (object?)null
        };

        // Try to read cached map if the configured memory store is the custom Chroma store.
        try
        {
            if (_memoryStore is CustomChromaMemoryStore chromaStore)
            {
                var cached = chromaStore.GetCachedCollectionsForDebug();
                result = result with { Cached = cached };
            }
            else
            {
                result = result with { Cached = "Memory store is not CustomChromaMemoryStore" };
            }
        }
        catch (Exception ex)
        {
            result = result with { Cached = $"Error reading cached map: {ex.Message}" };
        }

        // Optionally fetch live collection list from Chroma (may be slow) for comparison.
        if (refreshFromChroma)
        {
            try
            {
                if (_memoryStore is CustomChromaMemoryStore chromaStore)
                {
                    var live = await chromaStore.GetLiveCollectionsForDebugAsync(ct);
                    result = result with { Live = live };
                }
                else
                {
                    result = result with { Live = "Memory store is not CustomChromaMemoryStore" };
                }
            }
            catch (Exception ex)
            {
                result = result with { Live = $"Error fetching live collections: {ex.Message}" };
            }
        }

        return Ok(result);
    }
 }