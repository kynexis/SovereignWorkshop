using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Services;

namespace SovereignWorkshop.Weaver.Api.Controllers
{
    [ApiController]
    [Route("api/v1/diagnostics")]
    public class DiagnosticsController : ControllerBase
    {
        private readonly ISlotQueueManager _slotQueueManager;
        private readonly IBackgroundTaskQueue _bgQueue;
        private readonly ILogger<DiagnosticsController> _logger;

        public DiagnosticsController(
            ISlotQueueManager slotQueueManager,
            IBackgroundTaskQueue bgQueue,
            ILogger<DiagnosticsController> logger)
        {
            _slotQueueManager = slotQueueManager ?? throw new ArgumentNullException(nameof(slotQueueManager));
            _bgQueue = bgQueue ?? throw new ArgumentNullException(nameof(bgQueue));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        // GET /api/v1/diagnostics/queues
        // Returns per-slot queue lengths (for a reasonable slot range) and background queue diagnostics.
        [HttpGet("queues")]
        public IActionResult GetQueues()
        {
            try
            {
                // Probe a reasonable range of slot ids. Adjust MAX_SLOT_PROBE as needed for your deployment.
                const int MAX_SLOT_PROBE = 10;
                var slotInfo = new Dictionary<int, object>();
                for (int i = 0; i < MAX_SLOT_PROBE; i++)
                {
                    if (_slotQueueManager.IsSlotRegistered(i))
                    {
                        slotInfo[i] = new
                        {
                            registered = true,
                            length = _slotQueueManager.GetQueueLength(i)
                        };
                    }
                    else
                    {
                        slotInfo[i] = new { registered = false, length = 0 };
                    }
                }

                // Try to obtain background queue diagnostics. IBackgroundTaskQueue implementation may expose
                // GetQueuedCount and GetRecentErrors methods -- attempt cast to concrete type(s) used in this app.
                int? bgQueuedCount = null;
                IEnumerable<string>? recentErrors = null;

                // Common concrete locations: SovereignWorkshop.Librarian.Services.BackgroundTaskQueue or SovereignWorkshop.Utils.BackgroundTaskQueue
                if (_bgQueue is BackgroundTaskQueue bgConcrete)
                {
                    bgQueuedCount = bgConcrete.GetQueuedCount();
                    recentErrors = bgConcrete.GetRecentErrors();
                }
                else
                {
                    // Fallback attempt via reflection to call GetQueuedCount/GetRecentErrors if present on implementation.
                    try
                    {
                        var t = _bgQueue.GetType();
                        var getCount = t.GetMethod("GetQueuedCount");
                        if (getCount != null)
                        {
                            var countObj = getCount.Invoke(_bgQueue, null);
                            if (countObj is int cnt) bgQueuedCount = cnt;
                        }

                        var getErr = t.GetMethod("GetRecentErrors");
                        if (getErr != null)
                        {
                            var errsObj = getErr.Invoke(_bgQueue, null);
                            if (errsObj is IEnumerable<string> errs) recentErrors = errs;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "DiagnosticsController: reflection fallback for background queue diagnostics failed.");
                    }
                }

                var result = new
                {
                    slots = slotInfo,
                    background = new
                    {
                        queuedCount = bgQueuedCount,
                        recentErrors = recentErrors ?? Array.Empty<string>()
                    }
                };

                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DiagnosticsController: failed to collect diagnostics.");
                return StatusCode(500, "Failed to collect diagnostics.");
            }
        }

        // GET /api/v1/diagnostics/slot/{id}
        // Returns diagnostics for a single slot id.
        [HttpGet("slot/{id:int}")]
        public IActionResult GetSlot(int id)
        {
            try
            {
                var registered = _slotQueueManager.IsSlotRegistered(id);
                var length = registered ? _slotQueueManager.GetQueueLength(id) : 0;
                return Ok(new { slotId = id, registered, length });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DiagnosticsController: failed to get slot diagnostics for {SlotId}.", id);
                return StatusCode(500, "Failed to collect slot diagnostics.");
            }
        }
    }
}