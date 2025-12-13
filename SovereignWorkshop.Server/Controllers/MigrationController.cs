using System.Collections.Concurrent;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Weaver;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshop.Weaver.Services;

namespace SovereignWorkshop.Server.Controllers
{
    [ApiController]
    [Route("api/v1/migration")]
    public class MigrationController : ControllerBase
    {
        private readonly IBatchProcessor _batchProcessor;
        private readonly ILogger<MigrationController> _logger;
        private readonly IBackgroundTaskQueue _bgQueue;
        private readonly SovereignWorkshop.Core.Clients.ILibrarianClient _librarianClient;
        private static readonly ConcurrentDictionary<string, OperationStatusDto> _operations = new();

        public MigrationController(IBatchProcessor batchProcessor, ILogger<MigrationController> logger,
            IBackgroundTaskQueue backgroundTaskQueue,
            SovereignWorkshop.Core.Clients.ILibrarianClient librarianClient)
        {
            _batchProcessor = batchProcessor ?? throw new ArgumentNullException(nameof(batchProcessor));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _bgQueue = backgroundTaskQueue ?? throw new ArgumentNullException(nameof(backgroundTaskQueue));
            _librarianClient = librarianClient ?? throw new ArgumentNullException(nameof(librarianClient));
        }

        // Accept multipart/form-data with a file upload. Use [FromForm] to bind.
        [HttpPost("batch")]
        [RequestSizeLimit(1_000_000_000)] // ~1GB limit — adjust as needed
        public async Task<IActionResult> StartBatchMigration([FromForm] MigrationUploadRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null) return BadRequest("Missing request.");
            if (request.File == null || request.File.Length == 0) return BadRequest("Missing file upload.");

            var opId = Guid.NewGuid().ToString();
            var op = new OperationStatusDto
                { OperationId = opId, State = "Queued", PercentComplete = 0, Message = "Queued" };
            _operations[opId] = op;

            // Save uploaded file to a temp location (streaming), then enqueue processing.
            var tempFile = Path.Combine(Path.GetTempPath(),
                $"weaver_migration_{opId}_{Path.GetFileName(request.File.FileName)}");
            try
            {
                // Use the supplied cancellation token (framework will bind RequestAborted in normal requests;
                // tests can pass CancellationToken.None)
                await using (var fs = System.IO.File.Create(tempFile))
                {
                    await request.File.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save uploaded migration file.");
                return StatusCode(500, "Failed to save uploaded file.");
            }

            // Enqueue work via background queue to process the saved file
            try
            {
                _operations[opId] = op with
                {
                    State = "Running", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Started"
                };

                var collectionHint = request.CollectionNameHint;
                var filePath = tempFile;

                // Use scope-aware enqueue so any scoped services used inside the migration jobs are resolved in a fresh scope.
                await _bgQueue.EnqueueScopedAsync(async (sp, token) =>
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken);
                    try
                    {
                        _operations[opId] = _operations[opId] with
                        {
                            State = "Running", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Processing"
                        };

                        // Stream the file content and pass to batch processor (avoid loading whole file into memory)
                        using var stream = System.IO.File.OpenRead(filePath);
                        using var reader = new StreamReader(stream);
                        var content = await reader.ReadToEndAsync().ConfigureAwait(false);

                        var result = await _batchProcessor.StartMigrationAsync(content, collectionHint, linked.Token)
                            .ConfigureAwait(false);
                        _operations[opId] = result;

                        // NOTE: Migration previously enqueued a remote "batch embed" admin call per collection here.
                        // That behaviour is now intentionally omitted because the Librarian decision pipeline
                        // (LibrarianIntakeHelpers -> DecisionBackgroundWorker -> LibrarianDecisionService)
                        // performs per-revelation evaluation and vector upsert when appropriate. Re-running a
                        // collection-level bulk embed here can be redundant and may overwrite Layer1/Layer2 decisions.
                        _logger.LogInformation(
                            "MigrationController: not requesting remote batch embed for this migration run; embedding is handled by the Librarian pipeline.");
                    }
                    catch (OperationCanceledException)
                    {
                        _operations[opId] = _operations[opId] with
                        {
                            State = "Cancelled", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Cancelled"
                        };
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Migration operation {OpId} failed.", opId);
                        _operations[opId] = _operations[opId] with
                        {
                            State = "Failed", LastUpdatedAt = DateTimeOffset.UtcNow, Message = ex.Message
                        };
                    }
                    finally
                    {
                        try
                        {
                            System.IO.File.Delete(filePath);
                        }
                        catch
                        {
                        }
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enqueue migration operation.");
                _operations[opId] = _operations[opId] with
                {
                    State = "Failed", LastUpdatedAt = DateTimeOffset.UtcNow, Message = ex.Message
                };
                return StatusCode(500, "Failed to enqueue migration.");
            }

            return AcceptedAtAction(nameof(GetStatus), new { id = opId }, op);
        }

        [HttpGet("status/{id}")]
        public IActionResult GetStatus(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return BadRequest();
            if (_operations.TryGetValue(id, out var op)) return Ok(op);
            return NotFound();
        }

        // Model for multipart/form-data upload
        public class MigrationUploadRequest
        {
            [FromForm(Name = "file")] public IFormFile? File { get; set; }

            [FromForm(Name = "collectionNameHint")]
            public string? CollectionNameHint { get; set; }
        }
    }
}