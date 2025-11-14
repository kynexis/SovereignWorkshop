using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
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
        private readonly Data.LibrarianDbContext _db;

        public LibrarianController(ILibrarianService service, ILogger<LibrarianController> logger,
            Data.LibrarianDbContext db)
        {
            _service = service;
            _logger = logger;
            _db = db;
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

            // Persist a canonical record first (DB-first intake)
            // Create or find a Book using CollectionName if provided, otherwise use a default book
            var bookTitle = string.IsNullOrWhiteSpace(request.CollectionName)
                ? "Uncategorized"
                : request.CollectionName!;
            var book = await _db.Books.FirstOrDefaultAsync(b => b.Title == bookTitle, cancellationToken);
            if (book == null)
            {
                book = new Data.Book
                {
                    Title = bookTitle,
                    Preamble = null
                };
                _db.Books.Add(book);
                await _db.SaveChangesAsync(cancellationToken);
            }

            // Create a simple Part under the book to hold the incoming item (could be improved later)
            var part = new Data.Part
            {
                BookId = book.Id,
                Title = "Imported",
                Order = 1
            };
            _db.Parts.Add(part);
            await _db.SaveChangesAsync(cancellationToken);

            // Create the canonical RevelationItem record using the full summary candidate
            var title = request.SourceId ?? (request.SummaryCandidate.Length > 120
                ? request.SummaryCandidate.Substring(0, 120)
                : request.SummaryCandidate);
            var item = new Data.RevelationItem
            {
                PartId = part.Id,
                Title = title,
                RoleHint = null,
                CanonicalText = request.SummaryCandidate ?? string.Empty
            };

            _db.RevelationItems.Add(item);
            await _db.SaveChangesAsync(cancellationToken);

            // Set the SourceId so the background worker / intake processor can reference the canonical DB id.
            request.SourceId = item.Id.ToString();

            // Enqueue for background processing immediately, then return 202.
            await _service.EnqueueIntakeAsync(request, cancellationToken);
            return Accepted(new { id = item.Id });
        }

        [HttpPost("admin/seed")]
        public async Task<IActionResult> SeedFromFile([FromForm] IFormFile? file, [FromForm] string? serverPath,
            CancellationToken cancellationToken = default)
        {
            // Protect: only enabled when config flag is set
            if (!bool.TryParse(_db.Database.GetDbConnection().ConnectionString != null ? "true" : "true", out var _))
            {
                /* no-op to satisfy analyzer */
            }

            if (!(_db.Database.GetDbConnection() != null))
            {
                /* no-op */
            }

            var enabled = _db.GetService<IConfiguration>().GetValue<bool?>("Admin:EnableSeedingEndpoint") ?? false;
            if (!enabled)
            {
                return StatusCode(403, new { error = "Seeding endpoint disabled in configuration." });
            }

            string content;
            if (file != null)
            {
                using var sr = new StreamReader(file.OpenReadStream());
                content = await sr.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(serverPath))
            {
                if (!System.IO.File.Exists(serverPath))
                    return BadRequest(new { error = "serverPath not found." });
                content = await System.IO.File.ReadAllTextAsync(serverPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                return BadRequest(new { error = "Either file upload or serverPath form field is required." });
            }

            // Use same DB-first ingestion flow as /intake: create Book/Part/RevelationItem, then enqueue.
            var bookTitle = "Genesis-Document-Seed";
            var book = await _db.Books.FirstOrDefaultAsync(b => b.Title == bookTitle, cancellationToken);
            if (book == null)
            {
                book = new Data.Book { Title = bookTitle };
                _db.Books.Add(book);
                await _db.SaveChangesAsync(cancellationToken);
            }

            var part = new Data.Part { BookId = book.Id, Title = "SeedImported", Order = 1 };
            _db.Parts.Add(part);
            await _db.SaveChangesAsync(cancellationToken);

            var item = new Data.RevelationItem
            {
                PartId = part.Id,
                Title = content.Length > 120 ? content.Substring(0, 120) : content,
                RoleHint = null,
                CanonicalText = content
            };
            _db.RevelationItems.Add(item);
            await _db.SaveChangesAsync(cancellationToken);

            var intake = new IntakeRequest
            {
                SummaryCandidate = string.Empty, // Service will pull canonical text by SourceId
                CollectionName = bookTitle,
                SourceId = item.Id.ToString(),
                MetadataJson = "{}"
            };

            await _service.EnqueueIntakeAsync(intake, cancellationToken).ConfigureAwait(false);

            return Accepted(new { id = item.Id, message = "Seed accepted and queued for processing." });
        }
    }
}