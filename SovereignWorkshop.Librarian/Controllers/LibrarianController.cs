using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;

namespace SovereignWorkshop.Librarian.Controllers
{
    [ApiController]
    [Route("api/v1")]
    public class LibrarianController : ControllerBase
    {
        private readonly ILibrarianService _service;
        private readonly ILogger<LibrarianController> _logger;
        private readonly LibrarianDbContext _db;
        private readonly IChunker _chunker;
        private readonly LibrarianRepository _repo;
        private readonly IDecisionQueue _decisionQueue;
        private readonly IChromaClient _chroma;
        private readonly IBackgroundTaskQueue _bgQueue;

        public LibrarianController(ILibrarianService service, ILogger<LibrarianController> logger,
            LibrarianDbContext db, IChunker chunker, LibrarianRepository repo, IDecisionQueue decisionQueue,
            IChromaClient chroma, IBackgroundTaskQueue bgQueue)
        {
            _service = service;
            _logger = logger;
            _db = db;
            _chunker = chunker;
            _repo = repo;
            _decisionQueue = decisionQueue;
            _chroma = chroma ?? throw new ArgumentNullException(nameof(chroma));
            _bgQueue = bgQueue ?? throw new ArgumentNullException(nameof(bgQueue));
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
            if (string.IsNullOrWhiteSpace(request.SummaryCandidate))
                return BadRequest("SummaryCandidate is required.");

            var rawInput = request.SummaryCandidate.Trim();

            // 1. Detect JSON (The Weaver Fix) - Updated to use rawInput (cleaned) instead of trimmed
            // If the LLM returns a wrapper object (e.g. { "choices": [ { "text": "..." } ], ... })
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

                        // PASS no intakeThoughts (we removed chain-of-thought capture)
                        return await ProcessStructuredIntakeAsync(genesisData, request.SourceId, collectionHint,
                            cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Failed to parse JSON intake, falling back to text: {Message}", ex.Message);
                }
            }

            // 2. Fallback: Old "Flat" Logic.
            return await ProcessFlatIntakeAsync(request, null, cancellationToken);
        }

        // Admin: force processing of a single RevelationItem by Id
        // allow forcing a Layer2 decision directly via ?forceDecision=true
        [HttpPost("admin/process/{id:guid}")]
        public async Task<IActionResult> ProcessRevelationItem([FromRoute] Guid id,
            [FromQuery] bool forceDecision = false, CancellationToken cancellationToken = default)
        {
            // Guard: ensure admin seeding/ops enabled in config for dev
            var enabled = _db.GetService<IConfiguration>().GetValue<bool?>("Admin:EnableSeedingEndpoint") ?? false;
            if (!enabled)
            {
                return StatusCode(403, new { error = "Admin endpoints disabled in configuration." });
            }

            // Resolve the canonical item
            var rev = await _db.RevelationItems.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
            if (rev == null)
            {
                return NotFound(new { error = $"RevelationItem {id} not found." });
            }

            if (forceDecision)
            {
                // Immediately enqueue a Layer2 decision request for this RevelationItem.
                var collectionName = rev.Part?.Book?.Title ?? "Imported";
                var decisionReq = new DecisionRequest(rev.Id, rev.CanonicalText ?? string.Empty, collectionName, null);
                await _decisionQueue.Writer.WriteAsync(decisionReq, cancellationToken).ConfigureAwait(false);
                return Accepted(new { message = "Layer2 decision enqueued (forced)", id = rev.Id });
            }

            // Create an intake request that references the canonical DB entry and enqueue it.
            // Use the scalar FK (PartId) instead of dereferencing rev.Part (navigation may be null)
            var bookTitle = "Imported";
            if (rev.PartId != Guid.Empty)
            {
                var book = await _db.Books.FirstOrDefaultAsync(b => b.Id == rev.PartId, cancellationToken);
                if (book != null)
                {
                    bookTitle = book.Title ?? bookTitle;
                }
            }

            var intake = new IntakeRequest
            {
                SummaryCandidate = string.Empty,
                CollectionName = bookTitle,
                SourceId = rev.Id.ToString(),
                MetadataJson = "{}"
            };

            await _service.EnqueueIntakeAsync(intake, cancellationToken).ConfigureAwait(false);
            return Accepted(new { message = "Processing enqueued", id = rev.Id });
        }

        // Admin: force processing of multiple RevelationItems by Ids (body: array of GUIDs).
        // Example: POST /api/v1/admin/process-bulk  with JSON body ["guid1","guid2"]
        [HttpPost("admin/process-bulk")]
        public async Task<IActionResult> ProcessMultipleRevelationItems([FromBody] Guid[] ids,
            [FromQuery] bool forceDecision = true, CancellationToken cancellationToken = default)
        {
            var enabled = _db.GetService<IConfiguration>().GetValue<bool?>("Admin:EnableSeedingEndpoint") ?? false;
            if (!enabled)
            {
                return StatusCode(403, new { error = "Admin endpoints disabled in configuration." });
            }

            if (ids == null || ids.Length == 0)
            {
                return BadRequest(new { error = "Request body must contain an array of RevelationItem GUIDs." });
            }

            var results = new List<object>();
            foreach (var id in ids)
            {
                try
                {
                    var rev = await _db.RevelationItems.AsNoTracking()
                        .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
                    if (rev == null)
                    {
                        results.Add(new { id, status = "NotFound" });
                        continue;
                    }

                    if (forceDecision)
                    {
                        var collectionName = rev.Part?.Book?.Title ?? "Imported";
                        var decisionReq =
                            new DecisionRequest(rev.Id, rev.CanonicalText ?? string.Empty, collectionName);
                        await _decisionQueue.Writer.WriteAsync(decisionReq, cancellationToken).ConfigureAwait(false);
                        results.Add(new { id, status = "DecisionEnqueued" });
                    }
                    else
                    {
                        var bookTitle = "Imported";
                        if (rev.PartId != Guid.Empty)
                        {
                            var book = await _db.Books.FirstOrDefaultAsync(b => b.Id == rev.PartId, cancellationToken);
                            if (book != null) bookTitle = book.Title ?? bookTitle;
                        }

                        var intake = new IntakeRequest
                        {
                            SummaryCandidate = string.Empty,
                            CollectionName = bookTitle,
                            SourceId = rev.Id.ToString(),
                            MetadataJson = "{}"
                        };
                        await _service.EnqueueIntakeAsync(intake, cancellationToken).ConfigureAwait(false);
                        results.Add(new { id, status = "IntakeEnqueued" });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "ProcessMultipleRevelationItems: failed for {Id}", id);
                    results.Add(new { id, status = "Error", error = ex.Message });
                }
            }

            return Accepted(new { results });
        }

        // Admin: force processing of all RevelationItems in the database.
        [HttpPost("admin/seed")]
        [Consumes("multipart/form-data")]
        public async Task<IActionResult> SeedFromFile([FromForm] SeedFileRequest request,
            CancellationToken cancellationToken = default)
        {
            var enabled = _db.GetService<IConfiguration>().GetValue<bool?>("Admin:EnableSeedingEndpoint") ?? false;
            if (!enabled)
            {
                return StatusCode(403, new { error = "Seeding endpoint disabled in configuration." });
            }

            string content;
            if (request.File != null)
            {
                using var sr = new StreamReader(request.File.OpenReadStream());
                content = await sr.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(request.ServerPath))
            {
                if (!System.IO.File.Exists(request.ServerPath))
                    return BadRequest(new { error = "serverPath not found." });
                content = await System.IO.File.ReadAllTextAsync(request.ServerPath, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                return BadRequest(new { error = "Either file upload or serverPath form field is required." });
            }

            // Use chunker to parse the uploaded document into chunk candidates (which include Book/Part headers)
            var collectionName = string.IsNullOrWhiteSpace(request.CollectionName)
                ? "Genesis-Document"
                : request.CollectionName!;
            var candidates = _chunker.Chunk(content, collectionName).ToList();
            if (!candidates.Any())
            {
                return BadRequest(new { error = "No chunk candidates extracted from the seed file." });
            }

            // Group candidates by Book title (extracted from the candidate.Text header "Book: <title>")
            static string ExtractHeaderValue(string text, string prefix)
            {
                if (string.IsNullOrWhiteSpace(text)) return string.Empty;
                var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim()).ToList();
                var line = lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (line == null) return string.Empty;
                return line.Substring(prefix.Length).Trim();
            }

            static string NormalizeTitleForKey(string t)
            {
                if (string.IsNullOrWhiteSpace(t)) return string.Empty;
                return string.Join(" ",
                        t.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    .ToLowerInvariant();
            }

            var byBook = candidates.GroupBy(c => NormalizeTitleForKey(ExtractHeaderValue(c.Text, "Book:"))).ToList();
            // We still need to know the original (display) title for creation; map normalized -> sample original
            var originalBookTitle = candidates.ToLookup(c => NormalizeTitleForKey(ExtractHeaderValue(c.Text, "Book:")),
                c => ExtractHeaderValue(c.Text, "Book:"));
            // Track created RevelationItem ids to ensure we enqueue each one only once during seeding.
            var createdRevs = new HashSet<Guid>();

            foreach (var bookGroup in byBook)
            {
                var rawTitle = originalBookTitle[bookGroup.Key].FirstOrDefault();
                var bookTitle = string.IsNullOrWhiteSpace(rawTitle) ? collectionName : rawTitle;
                var book = await _repo.GetOrCreateBookByTitleAsync(bookTitle, cancellationToken).ConfigureAwait(false);

                // If any candidate in the book group has a BookPreamble, persist it on the Book
                var bookPreamble = bookGroup.Select(c => c.BookPreamble)
                    .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
                if (!string.IsNullOrWhiteSpace(bookPreamble) && string.IsNullOrWhiteSpace(book.Preamble))
                {
                    book.Preamble = bookPreamble.Trim();
                    _db.Books.Update(book);
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }

                // Partition by Part header inside each book
                var partsGroups = bookGroup.GroupBy(c => NormalizeTitleForKey(ExtractHeaderValue(c.Text, "Part:")));
                var originalPartTitle =
                    bookGroup.ToLookup(c => NormalizeTitleForKey(ExtractHeaderValue(c.Text, "Part:")),
                        c => ExtractHeaderValue(c.Text, "Part:"));
                foreach (var partGroup in partsGroups)
                {
                    var rawPartTitle = originalPartTitle[partGroup.Key].FirstOrDefault();
                    var partTitle = string.IsNullOrWhiteSpace(rawPartTitle) ? "Imported" : rawPartTitle;
                    var part = await _repo.GetOrCreatePartAsync(book.Id, partTitle, cancellationToken)
                        .ConfigureAwait(false);

                    // Skip empty part groups: if none of the candidates has meaningful body text, do not create the part/revelations.
                    const int MIN_MEANINGFUL_LEN = 20;
                    var hasMeaningful = partGroup.Any(c =>
                        !string.IsNullOrWhiteSpace(c.Text) && c.Text.Trim().Length >= MIN_MEANINGFUL_LEN);
                    if (!hasMeaningful)
                    {
                        // No meaningful content in this part grouping — skip it.
                        continue;
                    }

                    // For each candidate in this part, create a RevelationItem and then insert/update its chunk
                    foreach (var cand in partGroup)
                    {
                        // Skip any candidate that is clearly just the book header (defensive)
                        if (string.IsNullOrWhiteSpace(cand.Text) || cand.Text.Trim().Length < MIN_MEANINGFUL_LEN)
                            continue;

                        // Avoid duplicates: if a RevelationItem with the same canonical text and PartId already exists, reuse it instead of inserting.
                        // Normalize candidate canonical text to include Book+Part header for consistent identity.
                        // NOTE: cand.Text produced by Chunker may already include Book/Part headers (when chunker detected them).
                        // To avoid duplicated headers like:
                        //   Book: X
                        //   Part: Y
                        //   Book: X
                        //   Part: Y
                        // detect that and use cand.Text as-is when it already starts with "Book:" (or "Part:").
                        string rawCand = cand.Text?.Trim() ?? string.Empty;
                        string candidateCanonical;
                        var rawStart = rawCand.Length > 0
                            ? rawCand.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                                .FirstOrDefault()?.Trim() ?? string.Empty
                            : string.Empty;
                        if (rawStart.StartsWith("Book:", StringComparison.OrdinalIgnoreCase) ||
                            rawStart.StartsWith("Part:", StringComparison.OrdinalIgnoreCase))
                        {
                            // cand.Text already contains header lines — use it directly (idempotent)
                            candidateCanonical = rawCand;
                        }
                        else
                        {
                            candidateCanonical = $"Book: {book.Title}\nPart: {part.Title}\n\n{rawCand}";
                        }

                        var existingRev = await _db.RevelationItems.FirstOrDefaultAsync(r =>
                                r.PartId == part.Id && r.CanonicalText == candidateCanonical, cancellationToken)
                            .ConfigureAwait(false);

                        if (existingRev != null)
                        {
                            // Already present — no need to insert a duplicate RevelationItem. We still ensure chunk exists later.
                            // Use existingRev.Id for chunk linking.
                        }

                        RevelationItem rev;
                        if (existingRev != null)
                        {
                            rev = existingRev;
                        }
                        else
                        {
                            rev = new RevelationItem
                            {
                                PartId = part.Id,
                                Title = cand.Title?.Length > 120 ? cand.Title.Substring(0, 120) : cand.Title,
                                RoleHint = null,
                                // Persist canonical text with Book + Part header so RevelationItem.CanonicalText == Chunk.Text
                                CanonicalText = candidateCanonical
                            };
                            _db.RevelationItems.Add(rev);
                            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        }

                        // Persist part preamble (only first candidate in this part will carry PartPreamble)
                        var partPreambleCandidate = partGroup.Select(c => c.PartPreamble)
                            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
                        if (!string.IsNullOrWhiteSpace(partPreambleCandidate) &&
                            string.IsNullOrWhiteSpace(part.Preamble))
                        {
                            part.Preamble = partPreambleCandidate.Trim();
                            _db.Parts.Update(part);
                            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        }

                        // Convert candidate -> chunk entity
                        var canonicalForChunk = candidateCanonical;
                        var chunk = new Chunk
                        {
                            // Keep candidate-provided Id when present, otherwise derive deterministic id from canonical text+scope.
                            Id = cand.Id == Guid.Empty
                                ? CreateDeterministicGuid(collectionName + canonicalForChunk +
                                                          $"|book:{book.Id}|part:{part.Id}")
                                : cand.Id,
                            RevelationItemId = rev.Id,
                            PartId = part.Id,
                            BookId = book.Id,
                            // Use the top-level collectionName hint (do NOT use the book title for collection)
                            CollectionName = string.IsNullOrWhiteSpace(collectionName)
                                ? "Genesis-Memory-Core"
                                : collectionName,
                            ChunkType = cand.ChunkType,
                            SequenceInParent = cand.SequenceInParent,
                            Text = canonicalForChunk,
                            Title = cand.Title,
                            SourceHash = cand.SourceHash,
                            Version = 1,
                            CreatedUtc = DateTime.UtcNow,
                            UpdatedUtc = DateTime.UtcNow
                        };

                        // Add or update chunk idempotently
                        // Persist chunk metadata to relational DB only; defer embedding/upsert into Chroma until after decision.
                        var existing = await _db.Chunks.FindAsync(new object[] { chunk.Id }, cancellationToken)
                            .ConfigureAwait(false);
                        if (existing == null)
                        {
                            _db.Chunks.Add(chunk);
                        }
                        else
                        {
                            existing.RevelationItemId = chunk.RevelationItemId;
                            existing.PartId = chunk.PartId;
                            existing.BookId = chunk.BookId;
                            existing.CollectionName = chunk.CollectionName;
                            existing.ChunkType = chunk.ChunkType;
                            existing.SequenceInParent = chunk.SequenceInParent;
                            existing.Text = chunk.Text;
                            existing.Title = chunk.Title;
                            existing.SourceHash = chunk.SourceHash;
                            existing.Version = chunk.Version;
                            existing.UpdatedUtc = DateTime.UtcNow;
                        }

                        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);


                        if (!createdRevs.Contains(rev.Id))
                        {
                            // Track created revelation IDs for this seed run. We'll batch-embed and then evaluate Layer1 for each id.
                            createdRevs.Add(rev.Id);
                        }
                    }
                }
            }

            // Schedule background batch-embed per collection (book) via injected IBackgroundTaskQueue to avoid blocking the request.
            try
            {
                var idsSnapshot = createdRevs.ToList();
                // Enqueue background work that receives a scoped IServiceProvider when executed.
                await _bgQueue.EnqueueScopedAsync(async (sp, token) =>
                {
                    try
                    {
                        var scopedService = sp.GetRequiredService<ILibrarianService>();
                        _logger.LogInformation(
                            "SeedFromFile: starting background batch embed for collection {Collection}",
                            collectionName);
                        // Ensure vectors exist before running Layer1 decisions
                        await scopedService.BatchEmbedCollectionAsync(collectionName, token).ConfigureAwait(false);
                        _logger.LogInformation(
                            "SeedFromFile: completed background batch embed for collection {Collection}",
                            collectionName);

                        if (idsSnapshot.Count > 0)
                        {
                            _logger.LogInformation("SeedFromFile: evaluating Layer1 for {Count} seeded revelations",
                                idsSnapshot.Count);
                            await scopedService.EvaluateLayer1ForRevelationsAsync(idsSnapshot, collectionName, token)
                                .ConfigureAwait(false);
                            _logger.LogInformation("SeedFromFile: completed Layer1 evaluation for seeded revelations");
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        _logger.LogInformation(
                            "SeedFromFile: background batch embed cancelled for collection {Collection}",
                            collectionName);
                    }
                    catch (Exception exBg)
                    {
                        _logger.LogError(exBg,
                            "SeedFromFile: background batch embed / Layer1 evaluation failed for collection {Collection}",
                            collectionName);
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception exEnqueue)
            {
                _logger.LogError(exEnqueue, "SeedFromFile: failed to enqueue batch embed for collection {Collection}",
                    collectionName);
            }

            return Accepted(new
                { created = createdRevs.Count, message = "Seed accepted and queued for chunking/processing." });
        }

        // Admin: re-chunk a RevelationItem and embed the resulting chunks immediately.
        [HttpPost("admin/rechunk/{id:guid}")]
        public async Task<IActionResult> RechunkRevelation([FromRoute] Guid id, CancellationToken cancellationToken)
        {
            var enabled = _db.GetService<IConfiguration>().GetValue<bool?>("Admin:EnableSeedingEndpoint") ?? false;
            if (!enabled)
            {
                return StatusCode(403, new { error = "Admin endpoints disabled in configuration." });
            }

            // Resolve the canonical item
            var rev = await _db.RevelationItems.Include(r => r.Part).ThenInclude(p => p.Book)
                .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
            if (rev == null)
            {
                return NotFound(new { error = $"RevelationItem {id} not found." });
            }

            // Call service to re-chunk and embed
            try
            {
                await _service.RechunkRevelationAsync(rev.Id, cancellationToken).ConfigureAwait(false);
                return Ok(new { message = "Rechunk and embed scheduled/done", id = rev.Id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RechunkRevelation: failed for {Id}", rev.Id);
                return StatusCode(500, new { error = "Failed to re-chunk and embed item.", details = ex.Message });
            }
        }

        // Admin: embed all chunks in a collection in bulk (paged + batched).
        [HttpPost("admin/embed-collection")]
        public async Task<IActionResult> EmbedCollection([FromQuery] string collectionName,
            CancellationToken cancellationToken)
        {
            var enabled = _db.GetService<IConfiguration>().GetValue<bool?>("Admin:EnableSeedingEndpoint") ?? false;
            if (!enabled)
            {
                return StatusCode(403, new { error = "Admin endpoints disabled in configuration." });
            }

            if (string.IsNullOrWhiteSpace(collectionName))
            {
                return BadRequest(new { error = "collectionName query parameter is required." });
            }

            try
            {
                // Run the bulk embed (this will page through DB and upsert in _embeddingBatchSize)
                await _service.BatchEmbedCollectionAsync(collectionName, cancellationToken).ConfigureAwait(false);
                return Ok(new { message = "Bulk embed started/done", collection = collectionName });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499, new { error = "Bulk embed canceled" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "EmbedCollection: failed for {CollectionName}", collectionName);
                return StatusCode(500, new { error = "Bulk embed failed", details = ex.Message });
            }
        }

        private async Task<IActionResult> ProcessStructuredIntakeAsync(GenesisBookDto data, string? sourceId,
            string? collectionName, CancellationToken ct)
        {
            // Normalize collection name fallback (use provided hint or sensible default).
            var collectionNameFinal = string.IsNullOrWhiteSpace(collectionName)
                ? "Genesis-Memory-Core"
                : collectionName.Trim();

            // A. Find/Create Book
            var book = await _repo.GetOrCreateBookByTitleAsync(data.BookTitle, ct);
            if (!string.IsNullOrWhiteSpace(data.BookPreamble))
            {
                book.Preamble = data.BookPreamble;
                _db.Books.Update(book);
            }

            var createdIds = new List<Guid>();

            // B. Iterate Parts
            foreach (var partDto in data.Parts)
            {
                var part = await _repo.GetOrCreatePartAsync(book.Id, partDto.PartTitle, ct);
                if (!string.IsNullOrWhiteSpace(partDto.PartPreamble))
                {
                    part.Preamble = partDto.PartPreamble;
                    _db.Parts.Update(part);
                }

                // C. Iterate Sections (Revelations)
                foreach (var sect in partDto.Sections)
                {
                    // Create the canonical text blob for this specific revelation.
                    // Include Book and Part headers so the stored canonical text matches the chunk text and is unambiguous.
                    // This ensures RevelationItem.CanonicalText == Chunk.Text (as required).
                    var canonicalText =
                        $"Book: {book.Title}\nPart: {part.Title}\n\n## {sect.Title}\n* **Artifact:** {sect.Artifact}\n* **Revelation:** {sect.Revelation}";

                    // Create RevelationItem
                    var rev = new RevelationItem
                    {
                        PartId = part.Id,
                        Title = sect.Title,
                        RoleHint = "Weaver-JSON",
                        CanonicalText = canonicalText
                    };

                    _db.RevelationItems.Add(rev);
                    await _db.SaveChangesAsync(ct); // Save to get ID

                    // D. Create the Search Chunk (Vital for RAG)
                    var chunk = new Chunk
                    {
                        // Use deterministic GUID derived from canonical text so re-sends are idempotent
                        Id = CreateDeterministicGuid(collectionNameFinal + canonicalText +
                                                     $"|book:{book.Id}|part:{part.Id}"),
                        RevelationItemId = rev.Id,
                        PartId = part.Id,
                        BookId = book.Id,
                        // Use the provided collection hint or fallback (do NOT use the book title here).
                        CollectionName = collectionNameFinal,
                        ChunkType = "Revelation",
                        Text = canonicalText,
                        Title = sect.Title,
                        CreatedUtc = DateTime.UtcNow,
                        UpdatedUtc = DateTime.UtcNow
                    };


                    // E. Insert chunk to Chroma/DB
                    // Persist the chunk metadata to the relational DB only (do NOT upsert vectors to Chroma here).
                    // This lets decision logic run first (querying Chroma *without* the candidate being present).
                    var existingChunk = await _db.Chunks.FindAsync(new object[] { chunk.Id }, ct).ConfigureAwait(false);
                    if (existingChunk == null)
                    {
                        _db.Chunks.Add(chunk);
                    }
                    else
                    {
                        // Update the existing relational row fields (keep CreatedUtc if already set)
                        existingChunk.RevelationItemId = chunk.RevelationItemId;
                        existingChunk.PartId = chunk.PartId;
                        existingChunk.BookId = chunk.BookId;
                        existingChunk.CollectionName = chunk.CollectionName;
                        existingChunk.ChunkType = chunk.ChunkType;
                        existingChunk.SequenceInParent = chunk.SequenceInParent;
                        existingChunk.Text = chunk.Text;
                        existingChunk.Title = chunk.Title;
                        existingChunk.SourceHash = chunk.SourceHash;
                        existingChunk.Version = chunk.Version;
                        existingChunk.UpdatedUtc = DateTime.UtcNow;
                    }

                    await _db.SaveChangesAsync(ct).ConfigureAwait(false);

                    // persisted chunk metadata only; embedding/upsert will be done in a batch per-book later
                    // (this keeps structured intake fast and avoids heavy synchronous embedding work here)

                    // Enqueue intake for background processing so the Librarian pipeline will process this RevelationItem.
                    // This mirrors the behavior used in other intake paths (flat/seed) and ensures Chunk embedding
                    // and subsequent ArchivalDecision logic runs asynchronously.
                    if (!createdIds.Contains(rev.Id))
                    {
                        // Track created revelation IDs for this structured intake run. We will run batch embedding once
                        // and then evaluate Layer1 for each created revelation to decide whether to enqueue Layer2.
                        createdIds.Add(rev.Id);
                    }
                }
            }

            // After the whole book has been created/persisted, run a batched embed for the collection.
            // This uses LibrarianService.BatchEmbedCollectionAsync which pages DB and upserts in batches.
            try
            {
                // Fire-and-wait the batch embed so we know vectors exist before returning (optional).
                // enqueue a single BatchEmbedCollectionAsync per structured intake
                try
                {
                    if (createdIds.Count > 0)
                    {
                        // capture the collectionName  createdIds in the closure and schedule a single worker job
                        var idsSnapshot = createdIds.ToList(); // local copy
                        await _bgQueue.EnqueueScopedAsync(async (sp, token) =>
                        {
                            try
                            {
                                var scopedService = sp.GetRequiredService<ILibrarianService>();
                                _logger.LogInformation(
                                    "ProcessStructuredIntakeAsync: starting background batch embed for collection {Collection}",
                                    collectionName);
                                // Ensure vectors exist before running Layer1 decisions
                                await scopedService.BatchEmbedCollectionAsync(collectionName, token)
                                    .ConfigureAwait(false);
                                _logger.LogInformation(
                                    "ProcessStructuredIntakeAsync: completed background batch embed for collection {Collection}",
                                    collectionName);

                                // After embedding, evaluate Layer1 for each created RevelationItem and enqueue Layer2 only when Layer1 logic requires it.
                                if (idsSnapshot.Count > 0)
                                {
                                    _logger.LogInformation(
                                        "ProcessStructuredIntakeAsync: evaluating Layer1 for {Count} created revelations",
                                        idsSnapshot.Count);
                                    await scopedService
                                        .EvaluateLayer1ForRevelationsAsync(idsSnapshot, collectionName, token)
                                        .ConfigureAwait(false);
                                    _logger.LogInformation(
                                        "ProcessStructuredIntakeAsync: completed Layer1 evaluation for created revelations");
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                _logger.LogInformation(
                                    "ProcessStructuredIntakeAsync: background batch embed cancelled for collection {Collection}",
                                    collectionName);
                            }
                            catch (Exception exBg)
                            {
                                _logger.LogError(exBg,
                                    "ProcessStructuredIntakeAsync: background batch embed / Layer1 evaluation failed for collection {Collection}",
                                    collectionName);
                            }
                        }).ConfigureAwait(false);
                    }
                    else
                    {
                        _logger.LogDebug(
                            "ProcessStructuredIntakeAsync: no new revelations created; skipping background batch embed for collection {Collection}",
                            collectionNameFinal);
                    }
                }
                catch (Exception exEnqueue)
                {
                    _logger.LogError(exEnqueue,
                        "ProcessStructuredIntakeAsync: failed to enqueue batch embed for collection {Collection}",
                        collectionNameFinal);
                }

                _logger.LogInformation(
                    "ProcessStructuredIntakeAsync: completed batch embedding for collection {Collection}",
                    collectionNameFinal);
            }
            catch (Exception exBatch)
            {
                _logger.LogError(exBatch,
                    "ProcessStructuredIntakeAsync: batch embedding failed for collection {Collection}",
                    collectionNameFinal);
                // proceed — we still return Accepted; embeddings can be retried via admin endpoints if needed
            }

            return Accepted(new
                { message = "Structured intake processed", createdCount = createdIds.Count, book = book.Title });
        }

        // Helper: create a deterministic GUID from a string input (use SHA256 and first 16 bytes).
        // This makes Chunk.Id stable for the same canonical text, improving idempotency across re-sends.
        private static Guid CreateDeterministicGuid(string input)
        {
            if (string.IsNullOrEmpty(input)) return Guid.NewGuid();
            var bytes = System.Text.Encoding.UTF8.GetBytes(input);
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = sha.ComputeHash(bytes);
            // take first 16 bytes of hash to construct a GUID
            var guidBytes = new byte[16];
            Array.Copy(hash, 0, guidBytes, 0, 16);
            return new Guid(guidBytes);
        }

        private async Task<IActionResult> ProcessFlatIntakeAsync(IntakeRequest request, string? intakeThoughts,
            CancellationToken cancellationToken)
        {
            // Accept when EITHER a SummaryCandidate is provided OR a SourceId is provided (reprocess existing).
            if (request == null || (string.IsNullOrWhiteSpace(request.SummaryCandidate) &&
                                    string.IsNullOrWhiteSpace(request.SourceId)))
            {
                return BadRequest("Either SummaryCandidate or SourceId is required.");
            }

            // Normalize collection/book title (fallback to "Uncategorized") and collection hint fallback
            var bookTitle = string.IsNullOrWhiteSpace(request.CollectionName)
                ? "Uncategorized"
                : request.CollectionName!.Trim();
            var collectionNameFinal = string.IsNullOrWhiteSpace(request.CollectionName)
                ? "Genesis-Memory-Core"
                : request.CollectionName!.Trim();

            // Find or create Book and a default Part under it (idempotent)
            var book = await _repo.GetOrCreateBookByTitleAsync(bookTitle, cancellationToken).ConfigureAwait(false);
            var part = await _repo.GetOrCreatePartAsync(book.Id, "Imported", cancellationToken).ConfigureAwait(false);

            // Create or reuse a RevelationItem. If request.SourceId points to an existing GUID, prefer that existing item.
            RevelationItem? existing = null;
            if (!string.IsNullOrWhiteSpace(request.SourceId) && Guid.TryParse(request.SourceId, out var srcGuid))
            {
                existing = await _repo.GetRevelationItemAsync(srcGuid, cancellationToken).ConfigureAwait(false);
            }

            RevelationItem rev;
            if (existing != null)
            {
                rev = existing;
                // If canonical text is empty but we were given a SummaryCandidate, update it (non-destructive).
                if (string.IsNullOrWhiteSpace(rev.CanonicalText) &&
                    !string.IsNullOrWhiteSpace(request.SummaryCandidate))
                {
                    // Prepend Book/Part headers to canonical text to ensure consistency with chunk text.
                    rev.CanonicalText = $"Book: {book.Title}\nPart: {part.Title}\n\n{request.SummaryCandidate}";
                    _db.RevelationItems.Update(rev);
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                // create new RevelationItem
                var title = MakeTitleFromText(request.SummaryCandidate ?? string.Empty);
                // Build canonical text that includes Book + Part to keep RevelationItem.CanonicalText == Chunk.Text
                var canonical = $"Book: {book.Title}\nPart: {part.Title}\n\n{request.SummaryCandidate ?? string.Empty}";
                rev = new RevelationItem
                {
                    PartId = part.Id,
                    Title = title,
                    RoleHint = null,
                    CanonicalText = canonical
                };
                _db.RevelationItems.Add(rev);
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            // Ensure SourceId references the canonical row for background worker traceability
            request.SourceId = rev.Id.ToString();

            // === NEW LOGIC: Store extracted thoughts in MetadataJson for the background worker ===
            if (!string.IsNullOrWhiteSpace(intakeThoughts))
            {
                // Key and value are serialized separately to allow for simple string manipulation merging
                var thoughtKey = "\"initialThoughts\": " +
                                 System.Text.Json.JsonSerializer.Serialize(intakeThoughts.Trim());

                if (string.IsNullOrWhiteSpace(request.MetadataJson) || request.MetadataJson.Trim() == "{}")
                {
                    // Simple case: no existing metadata, create a new object: {"initialThoughts": "..."}
                    request.MetadataJson = "{" + thoughtKey + "}";
                }
                else
                {
                    // Simple case: assume it's a valid JSON object and insert the new key before the final '}'
                    var trimmedMetadata = request.MetadataJson.Trim().TrimEnd('}');
                    // Add a comma if the existing content is not empty (i.e., not just '{')
                    request.MetadataJson = trimmedMetadata + (trimmedMetadata.EndsWith('{') ? string.Empty : ",") +
                                           thoughtKey + "}";
                }
            }

            // Ensure the queue receives the collection hint so downstream embedding uses the correct Chroma collection.
            request.CollectionName = collectionNameFinal;
            // Enqueue for background processing (this returns immediately)
            await _service.EnqueueIntakeAsync(request, cancellationToken).ConfigureAwait(false);

            // Return 202 Accepted with canonical id
            return Accepted(new { id = rev.Id });
        }

        // Helper: build a concise title from a block of text/markdown.
        // Prefer a Markdown heading if present, otherwise the first non-empty line; fallback to a trimmed substring.
        private static string MakeTitleFromText(string text, int maxLen = 120)
        {
            if (string.IsNullOrWhiteSpace(text)) return "Untitled";

            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToArray();

            if (lines.Length == 0) return "Untitled";

            // Prefer a heading line (#, ##, ###...)
            var heading = lines.FirstOrDefault(l => l.StartsWith("#"));
            var candidate = heading ?? lines[0];

            // Remove leading markdown heading markers if present
            candidate = Regex.Replace(candidate, @"^\s*#+\s*", string.Empty).Trim();

            if (candidate.Length <= maxLen) return candidate;

            var trimmed = candidate.Substring(0, maxLen);
            var lastSpace = trimmed.LastIndexOf(' ');
            if (lastSpace > 0) trimmed = trimmed.Substring(0, lastSpace);
            return trimmed + "...";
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