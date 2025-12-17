using System.Collections.Concurrent;
using SovereignWorkshop.Core.Clients;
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
        private readonly ILogger<MigrationController> _logger;
        private readonly IBackgroundTaskQueue _bgQueue;
        private readonly IConfiguration _configuration;
        private readonly IWeaverApiClient _weaverApiClient;
        private static readonly ConcurrentDictionary<string, OperationStatusDto> Operations = new();

        public MigrationController(ILogger<MigrationController> logger,
            IBackgroundTaskQueue backgroundTaskQueue,
            IConfiguration configuration,
            IWeaverApiClient weaverApiClient)
        {
            _weaverApiClient = weaverApiClient ?? throw new ArgumentNullException(nameof(weaverApiClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _bgQueue = backgroundTaskQueue ?? throw new ArgumentNullException(nameof(backgroundTaskQueue));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        }

        // Accept multipart/form-data with a file upload. Use [FromForm] to bind.
        [HttpPost("batch")]
        [RequestSizeLimit(1_000_000_000)] // ~1GB limit — adjust as needed
        public async Task<IActionResult> StartBatchMigration([FromForm] MigrationUploadRequest? request,
            CancellationToken cancellationToken)
        {
            if (request == null) return BadRequest("Missing request.");
            if (request.File == null || request.File.Length == 0) return BadRequest("Missing file upload.");

            var opId = Guid.NewGuid().ToString();
            var op = new OperationStatusDto
                { OperationId = opId, State = "Queued", PercentComplete = 0, Message = "Queued" };
            Operations[opId] = op;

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
                Operations[opId] = op with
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
                        Operations[opId] = Operations[opId] with
                        {
                            State = "Running", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Processing"
                        };

                        // Stream the file content and pass to batch processor (avoid loading whole file into memory)
                        // Prefer streaming upload to Weaver API to avoid loading large files into memory.
                        var result = (OperationStatusDto?)null;
                        try
                        {
                            var resp = await _weaverApiClient
                                .PostMigrationMultipartAsync(filePath, collectionHint, linked.Token)
                                .ConfigureAwait(false);
                            // If your multipart returns an OperationStatusDto, PostMigrationMultipartAsync already returns it.
                            result = resp;
                        }
                        catch (Exception exMultipart)
                        {
                            _logger.LogWarning(exMultipart,
                                "Multipart upload to Weaver failed, falling back to in-process read-and-post.");
                            // fallback: read content and post as JSON (keeps compatibility with StartMigrationFromContentAsync)
                            var content = await System.IO.File.ReadAllTextAsync(filePath, linked.Token)
                                .ConfigureAwait(false);
                            result = await _weaverApiClient
                                .StartMigrationFromContentAsync(content, collectionHint, linked.Token)
                                .ConfigureAwait(false);
                        }

                        Operations[opId] = result;

                        _logger.LogInformation(
                            "MigrationController: migration operation {OpId} completed with status {Status}.", opId,
                            result.State);

                        // Optionally request remote batch embed per collection — controlled by config flag so tests
                        // and operators can opt-in when a full collection re-embed is desired.
                        var triggerRemote = _configuration.GetValue<bool>("Migration:TriggerRemoteEmbed", false);
                        if (triggerRemote &&
                            string.Equals(result.State, "Succeeded", StringComparison.OrdinalIgnoreCase)
                            && result.CollectionsTouched != null && result.CollectionsTouched.Count > 0)
                        {
                            foreach (var coll in result.CollectionsTouched.Distinct(StringComparer.OrdinalIgnoreCase))
                            {
                                var collectionToEmbed = coll;
                                await _bgQueue.EnqueueScopedAsync(async (sp2, token2) =>
                                {
                                    try
                                    {
                                        var librarianClient = sp2.GetRequiredService<SovereignWorkshop.Core.Clients.ILibrarianClient>();
                                        _logger.LogInformation(
                                            "MigrationController: requesting remote batch embed for collection {Collection}",
                                            collectionToEmbed);
                                        var resp = await librarianClient.TriggerEmbedCollectionAsync(collectionToEmbed, token2).ConfigureAwait(false);
                                        if (!resp.IsSuccessStatusCode)
                                        {
                                            _logger.LogWarning(
                                                "MigrationController: remote embed request for {Collection} returned {Status}",
                                                collectionToEmbed, resp.StatusCode);
                                            _bgQueue.ReportError(new InvalidOperationException($"Remote embed request failed: {resp.StatusCode}"));
                                        }
                                        else
                                        {
                                            _logger.LogInformation(
                                                "MigrationController: remote embed requested for collection {Collection}",
                                                collectionToEmbed);
                                        }
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        _logger.LogInformation(
                                            "MigrationController: remote batch embed cancelled for collection {Collection}",
                                            collectionToEmbed);
                                    }
                                    catch (Exception exBg)
                                    {
                                        _logger.LogError(exBg,
                                            "MigrationController: failed to request remote batch embed for collection {Collection}",
                                            collectionToEmbed);
                                        _bgQueue.ReportError(exBg);
                                    }
                                }).ConfigureAwait(false);
                            }
                        }
                        else
                        {
                            _logger.LogDebug("MigrationController: remote batch embed not triggered (config or no collections).");
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        Operations[opId] = Operations[opId] with
                        {
                            State = "Cancelled", LastUpdatedAt = DateTimeOffset.UtcNow, Message = "Cancelled"
                        };
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Migration operation {OpId} failed.", opId);
                        Operations[opId] = Operations[opId] with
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
                            // ignored
                        }
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enqueue migration operation.");
                Operations[opId] = Operations[opId] with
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
            if (Operations.TryGetValue(id, out var op)) return Ok(op);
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