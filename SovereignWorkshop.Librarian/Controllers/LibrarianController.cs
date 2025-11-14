using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Librarian.Models;
using SovereignWorkshop.Librarian.Services;

namespace SovereignWorkshop.Librarian.Controllers
{
    [ApiController]
    [Route("api/v1")]
    public class LibrarianController : ControllerBase
    {
        private readonly ILibrarianService _service;
        private readonly ILogger<LibrarianController> _logger;

        public LibrarianController(ILibrarianService service, ILogger<LibrarianController> logger)
        {
            _service = service;
            _logger = logger;
        }

        [HttpGet("health")]
        public IActionResult Health() => Ok(new { status = "ok" });

        [HttpPost("retrieve")]
        public async Task<IActionResult> Retrieve([FromBody] RetrieveRequest request,
            CancellationToken cancellationToken)
        {
            // === DEBUG: log raw request body/headers to confirm model binding ===
            try
            {
                // Ensure the request body can be read multiple times
                Request.EnableBuffering();
                using var reader = new StreamReader(Request.Body, leaveOpen: true);
                Request.Body.Position = 0;
                var raw = await reader.ReadToEndAsync().ConfigureAwait(false);
                Request.Body.Position =
                    0; // reset so model binding (already happened) / other readers can still read if needed

                _logger.LogDebug("LibrarianController.Retrieve: Raw request body: {RawBody}", raw);
                foreach (var h in Request.Headers)
                {
                    _logger.LogDebug("LibrarianController.Retrieve: Header {Header}: {Value}", h.Key,
                        h.Value.ToString());
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read raw request body for debug logging.");
            }
            // === end debug logging ===

            if (request == null || string.IsNullOrWhiteSpace(request.Query) &&
                string.IsNullOrWhiteSpace(request.CollectionName))
            {
                return BadRequest("Either Query or CollectionName must be provided.");
            }

            var resp = await _service.RetrieveAsync(request, cancellationToken);
            return Ok(resp);
        }

        [HttpPost("intake")]
        public async Task<IActionResult> Intake([FromBody] IntakeRequest request, CancellationToken cancellationToken)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.SummaryCandidate))
            {
                return BadRequest("SummaryCandidate is required.");
            }

            // Enqueue for background processing immediately, then return 202.
            await _service.EnqueueIntakeAsync(request, cancellationToken);
            return Accepted();
        }

        // Diagnostics: return recent intake decisions (helpful for tuning)
        [HttpGet("diagnostics/intake-history")]
        public IActionResult GetIntakeHistory()
        {
            // Resolve concrete service from DI so we don't need to change the ILibrarianService interface.
            var concrete = HttpContext.RequestServices.GetService(typeof(LibrarianService)) as LibrarianService;
            if (concrete == null)
            {
                return StatusCode(500,
                    new { error = "Diagnostics not available: concrete LibrarianService not resolvable." });
            }

            var list = concrete.GetRecentIntakeDecisions();
            return Ok(new { recentIntakeDecisions = list });
        }
    }
}