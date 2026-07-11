using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Librarian.Utils;

namespace SovereignWorkshop.Librarian.Controllers
{
    [ApiController]
    [Route("api/v1")]
    public class LibrarianController : ControllerBase
    {
        private readonly ILibrarianService _service;
        private readonly ILogger<LibrarianController> _logger;
        private readonly LibrarianDbContext _db;
        private readonly LibrarianRepository _repo;
        private readonly IChromaClient _chroma;
        private readonly IBackgroundTaskQueue _bgQueue;
        private readonly ISessionSummaryService _sessionSummaryService;
        private readonly ILibrarianSessionSummarizer _librarianSessionSummarizer;

        public LibrarianController(ILibrarianService service, ILogger<LibrarianController> logger,
            LibrarianDbContext db, IChunker chunker, LibrarianRepository repo, IDecisionQueue decisionQueue,
            IChromaClient chroma, IBackgroundTaskQueue bgQueue, ISessionSummaryService sessionSummaryService,
            ILibrarianSessionSummarizer librarianSessionSummarizer)
        {
            _service = service;
            _logger = logger;
            _db = db;
            _repo = repo;
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _bgQueue = bgQueue ?? throw new ArgumentNullException(nameof(bgQueue));
            _sessionSummaryService = sessionSummaryService ?? throw new ArgumentNullException(nameof(sessionSummaryService));
            _librarianSessionSummarizer = librarianSessionSummarizer ?? throw new ArgumentNullException(nameof(librarianSessionSummarizer));
        }

        [HttpGet("health")]
        public IActionResult Health() => Ok(new { status = "ok" });

        [HttpPost("archive-volume")]
        public async Task<IActionResult> IntakeArchiveVolume([FromBody] Core.Models.Weaver.ArchiveVolumeDto volume, CancellationToken cancellationToken)
        {
            if (volume == null || !volume.Lines.Any())
                return BadRequest("Volume with lines is required.");

            // Assign ID if not set
            if (volume.Id == Guid.Empty)
                volume.Id = Guid.NewGuid();
            volume.CreatedUtc = DateTime.UtcNow;
            volume.Pending = true;

            // Fix VolumeId on lines
            foreach (var line in volume.Lines)
            {
                if (line.Id == Guid.Empty)
                    line.Id = Guid.NewGuid();
                line.VolumeId = volume.Id;
                line.CreatedUtc = DateTime.UtcNow;
            }

            // Store in DB
            await _db.ArchiveVolumes.AddAsync(volume, cancellationToken);
            await _db.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Stored archive volume {VolumeId} for conversation {ConversationId} with {LineCount} lines.",
                volume.Id, volume.ConversationId, volume.Lines.Count);

            // Enqueue background session summarization on System B's 4B model
            var volId = volume.Id;
            var conversationId = volume.ConversationId ?? string.Empty;
            // Serialize only scalar fields to avoid circular Volume <-> Lines navigation cycle
            var linesData = volume.Lines.Select(l => new
            {
                l.Id,
                l.VolumeId,
                l.Sequence,
                l.JsonLine,
                l.CreatedUtc,
                l.ServerMessageId
            }).ToList();
            var linesJson = System.Text.Json.JsonSerializer.Serialize(linesData);
            await _bgQueue.EnqueueScopedAsync(async (sp, ct) =>
            {
                try
                {
                    var summarizer = sp.GetRequiredService<ILibrarianSessionSummarizer>();
                    var db = sp.GetRequiredService<LibrarianDbContext>();
                    var logger = sp.GetRequiredService<ILogger<LibrarianController>>();

                    // Reconstruct volume from serialized scalar data (original DbContext is disposed by now)
                    var restoredLines = System.Text.Json.JsonSerializer.Deserialize<List<Core.Models.Weaver.ArchiveLineDto>>(linesJson,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = false }) ?? new List<Core.Models.Weaver.ArchiveLineDto>();
                    var restoredVolume = new Core.Models.Weaver.ArchiveVolumeDto
                    {
                        Id = volId,
                        ConversationId = conversationId,
                        Lines = restoredLines
                    };

                    var summaryText = await summarizer.SummarizeVolumeAsync(restoredVolume, ct);

                    if (!string.IsNullOrWhiteSpace(summaryText))
                    {
                        // Store session summary in DB (using scoped DbContext)
                        var summary = new Data.Entities.SessionSummary
                        {
                            Id = Guid.NewGuid(),
                            SessionId = conversationId,
                            Content = summaryText,
                            CreatedUtc = DateTime.UtcNow
                        };

                        await db.SessionSummaries.AddAsync(summary, ct);
                        await db.SaveChangesAsync(ct);

                        // Enqueue ChromaDB embedding processing
                        var sessionSummaryService = sp.GetRequiredService<ISessionSummaryService>();
                        await sessionSummaryService.ProcessSessionSummaryAsync(summary, ct);

                        logger.LogInformation("Session summary stored and queued for embedding (volume {VolumeId}, summary {SummaryId}).", volId, summary.Id);
                    }
                }
                catch (Exception ex)
                {
                    var logger = sp.GetRequiredService<ILogger<LibrarianController>>();
                    logger.LogError(ex, "Background session summarization failed for volume {VolumeId}.", volId);
                }
            });

            return Accepted(new { volumeId = volume.Id, message = "Archive volume accepted for processing." });
        }

        [HttpGet("archive-volume/archived-message-ids")]
        public async Task<IActionResult> GetArchivedMessageIds([FromQuery] string conversationId)
        {
            if (string.IsNullOrWhiteSpace(conversationId))
                return BadRequest("conversationId is required.");

            var ids = await _db.ArchiveVolumes
                .Where(v => v.ConversationId == conversationId)
                .SelectMany(v => v.Lines)
                .Where(l => l.ServerMessageId.HasValue)
                .Select(l => l.ServerMessageId!.Value)
                .Distinct()
                .ToListAsync();

            return Ok(new { archivedMessageIds = ids });
        }

        [HttpPost("intake/session-summary")]
        public async Task<IActionResult> IntakeSessionSummary([FromBody] SessionSummaryIntakeRequest request, CancellationToken cancellationToken)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.SessionId) || string.IsNullOrWhiteSpace(request.Content))
            {
                return BadRequest("SessionId and Content are required.");
            }

            var summary = new Data.Entities.SessionSummary
            {
                Id = Guid.NewGuid(),
                SessionId = request.SessionId,
                Content = request.Content,
                CreatedUtc = DateTime.UtcNow
            };

            await _db.SessionSummaries.AddAsync(summary, cancellationToken);
            await _db.SaveChangesAsync(cancellationToken);

            // Enqueue the processing to run in the background.
            await _bgQueue.EnqueueScopedAsync(async (sp, ct) =>
            {
                var sessionSummaryService = sp.GetRequiredService<ISessionSummaryService>();
                await sessionSummaryService.ProcessSessionSummaryAsync(summary, ct);
            });

            return Accepted(new { id = summary.Id, message = "Session summary intake accepted for background processing." });
        }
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

            if (string.IsNullOrWhiteSpace(request.Query) &&
                (request.CollectionNames == null || !request.CollectionNames.Any()))
            {
                return BadRequest("Either Query or CollectionName must be provided.");
            }

            var resp = await _service.RetrieveAsync(request, cancellationToken);
            return Ok(resp);
        }

        [HttpPost("intake")]
        public async Task<IActionResult> Intake([FromBody] IntakeRequest request, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.SummaryCandidate))
                return BadRequest("SummaryCandidate is required.");

            var rawInput = request.SummaryCandidate.Trim();

            // Strip leading <think> tags if they leaked into the candidate
            if (rawInput.StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
            {
                var closeIndex = rawInput.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
                if (closeIndex >= 0)
                {
                    rawInput = rawInput.Substring(closeIndex + "</think>".Length).Trim();
                }
                else
                {
                    rawInput = rawInput.Substring("<think>".Length).Trim();
                }
            }

            // 1. Detect JSON (The Weaver Fix) - Updated to use rawInput (cleaned) instead of trimmed
            if (rawInput.StartsWith("{") && rawInput.Contains("\"choices\""))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(rawInput);
                    if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                        choices.ValueKind == System.Text.Json.JsonValueKind.Array && choices.GetArrayLength() > 0)
                    {
                        var first = choices[0];
                        if (first.ValueKind == System.Text.Json.JsonValueKind.Object &&
                            first.TryGetProperty("text", out var textElem))
                        {
                            string inner;
                            if (textElem.ValueKind == System.Text.Json.JsonValueKind.String)
                                inner = textElem.GetString() ?? string.Empty;
                            else
                                inner = textElem.GetRawText();

                            inner = inner.Trim();

                            if (inner.StartsWith("\"") && inner.EndsWith("\""))
                            {
                                try
                                {
                                    inner = System.Text.Json.JsonSerializer.Deserialize<string>(inner) ?? inner;
                                }
                                catch
                                {
                                }
                            }

                            rawInput = inner;
                        }
                    }
                }
                catch (System.Text.Json.JsonException)
                {
                    // ignore
                }
            }

            if (rawInput.StartsWith("{") && rawInput.EndsWith("}"))
            {
                try
                {
                    var genesisData = System.Text.Json.JsonSerializer.Deserialize<GenesisBookDto>(rawInput,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (genesisData != null)
                    {
                        var collectionHint = string.IsNullOrWhiteSpace(request.CollectionName)
                            ? null
                            : request.CollectionName;

                        // PASS dependencies into the helper and handle the HelperResult
                        var helperResult = await LibrarianIntakeHelpers.ProcessStructuredIntakeAsync(
                            genesisData,
                            request.SourceId,
                            collectionHint,
                            _db,
                            _repo,
                            _bgQueue,
                            _logger,
                            _service,
                            cancellationToken);

                        if (helperResult.StatusCode == 202)
                            return Accepted(helperResult.Body);
                        return StatusCode(helperResult.StatusCode, helperResult.Body);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Failed to parse JSON intake, falling back to text: {Message}", ex.Message);
                }
            }
            // 2. Fallback: Old "Flat" Logic.
            var flatResult = await LibrarianIntakeHelpers.ProcessFlatIntakeAsync(
                request,
                null,
                _db,
                _repo,
                _bgQueue,
                _logger,
                _service,
                cancellationToken);

            if (flatResult.StatusCode == 202)
                return Accepted(flatResult.Body);

            return StatusCode(flatResult.StatusCode, flatResult.Body);
        }

        [HttpPost("intake/delete-session-collection")]
        public async Task<IActionResult> DeleteSessionCollection([FromBody] SessionCollectionDeleteRequest request, CancellationToken cancellationToken)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.SessionId))
            {
                return BadRequest("SessionId is required.");
            }

            var sessionId = request.SessionId;

            await _bgQueue.EnqueueScopedAsync(async (sp, ct) =>
            {
                var chromaClient = sp.GetRequiredService<IChromaClient>();
                var logger = sp.GetRequiredService<ILogger<LibrarianController>>();

                try
                {
                    await chromaClient.DeleteCollectionAsync(sessionId, ct).ConfigureAwait(false);
                    logger.LogInformation("Deleted ChromaDB collection {CollectionName}.", sessionId);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to delete ChromaDB collection {CollectionName}. Collection may not exist.", sessionId);
                }
            });

            return Accepted(new { sessionId, message = "Session collection deletion accepted for background processing." });
        }

        // Lightweight collection-listing endpoint that returns Chroma collections.
        // Intended for UI / bridge validation. Returns basic metadata using ChromaClient.
        [HttpGet("collections")]
        public async Task<IActionResult> ListCollections(CancellationToken cancellationToken)
        {
            try
            {
                // Use ChromaClient to list collections
                var chromaCols = await _chroma.ListCollectionsAsync(cancellationToken).ConfigureAwait(false);

                // Map to a lightweight DTO expected by server bridge & client (id as string = chroma external id)
                var outList = chromaCols.Select(c => new
                {
                    id = c.Id, // string id from Chroma
                    name = c.Name,
                    externalCollectionId = c.Id,
                    dimension = c.Dimension
                }).ToList();

                return Ok(outList);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ListCollections failed.");
                return StatusCode(500, new { error = ex.Message });
            }
        }
    }
}