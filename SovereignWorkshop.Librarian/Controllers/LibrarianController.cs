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
        public async Task<IActionResult> Retrieve([FromBody] RetrieveRequest request, CancellationToken cancellationToken)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Query) && string.IsNullOrWhiteSpace(request.CollectionName))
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
    }
}