using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Librarian.Utils;

namespace SovereignWorkshop.Librarian.Controllers;

[ApiController]
[Route("api/v1")]
public class LibrarianAdminController : ControllerBase
{
    private readonly ILibrarianService _service;
    private readonly ILogger<LibrarianController> _logger;
    private readonly LibrarianDbContext _db;
    private readonly IChunker _chunker;
    private readonly LibrarianRepository _repo;
    private readonly IDecisionQueue _decisionQueue;
    private readonly IChromaClient _chroma;
    private readonly IBackgroundTaskQueue _bgQueue;

    public LibrarianAdminController(ILibrarianService service, ILogger<LibrarianController> logger,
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

    /// Seeds the application data from a file or a specified server path. This method processes the input data,
    /// parses it into structured chunks, and schedules background tasks for further processing.
    /// <param name="request">The request containing the file or server path to seed from, and optional metadata such as collection name.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests and gracefully handle task interruptions.</param>
    /// <returns>An `IActionResult` indicating the result of the operation. If successful, it returns an Accepted response with the number of items scheduled for processing.
    /// Returns BadRequest for invalid input, or Forbidden if the seeding endpoint is disabled in the configuration.</returns>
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
                    // NOTE: cand.Text produced by BookChunker may already include Book/Part headers (when chunker detected them).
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
                            ? LibrarianGeneralHelpers.CreateDeterministicGuid(collectionName + canonicalForChunk +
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
                        // SourceHash provided by the IChunker is used here.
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
                        "SeedFromFile: starting background processing for collection {Collection}",
                        collectionName);
                    // IMPORTANT: Run Layer1 evaluation BEFORE embedding the newly-created chunks.
                    // This prevents the candidate(s) from being visible in Chroma when Layer1 compares against existing content.
                    if (idsSnapshot.Count > 0)
                    {
                        _logger.LogInformation("SeedFromFile: evaluating Layer1 for {Count} seeded revelations",
                            idsSnapshot.Count);
                        await scopedService.EvaluateLayer1ForRevelationsAsync(idsSnapshot, collectionName, token)
                            .ConfigureAwait(false);
                        _logger.LogInformation("SeedFromFile: completed Layer1 evaluation for seeded revelations");
                    }

                    // FIXED: Do NOT run BatchEmbedCollectionAsync here. 
                    // EvaluateLayer1 handles upsert for Auto-Accepted items.
                    // DecisionBackgroundWorker handles upsert for Layer2-Accepted items.
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation(
                        "SeedFromFile: background processing cancelled for collection {Collection}",
                        collectionName);
                }
                catch (Exception exBg)
                {
                    _logger.LogError(exBg,
                        "SeedFromFile: background Layer1 evaluation failed for collection {Collection}",
                        collectionName);
                }
            }).ConfigureAwait(false);
        }
        catch (Exception exEnqueue)
        {
            _logger.LogError(exEnqueue, "SeedFromFile: failed to enqueue processing for collection {Collection}",
                collectionName);
        }

        return Accepted(new
            { created = createdRevs.Count, message = "Seed accepted and queued for chunking/processing." });
    }

    /// Processes a single RevelationItem identified by its unique identifier. This method allows forced processing
    /// via a Layer2 decision or performs standard intake processing by enqueuing a task for the item.
    /// Validates the item and ensures that the operation is permitted by the service configuration.
    /// <param name="id">The unique identifier of the RevelationItem to process.</param>
    /// <param name="forceDecision">A boolean flag indicating if a Layer2 decision should be forced for the item. If true, a decision request is enqueued immediately.</param>
    /// <param name="cancellationToken">A token used to propagate notification if operations should be canceled.</param>
    /// <returns>An `IActionResult` indicating the outcome of the operation. Returns Accepted if the item was successfully enqueued
    /// for processing or decision, NotFound if the item does not exist, or Forbidden if the operation is disabled in the configuration.</returns>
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

    /// Processes multiple RevelationItem entities specified by their unique identifiers. This method retrieves RevelationItems
    /// from the database, applies forced decision processing if specified, and logs the results of the operation accordingly.
    /// Handles errors gracefully for each item and returns a detailed status for all processed items.
    /// <param name="ids">An array of unique identifiers (GUIDs) representing the RevelationItem entities to be processed.</param>
    /// <param name="forceDecision">A boolean flag indicating whether to override the default decision logic and force processing of the items.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests and gracefully terminate the operation if detected.</param>
    /// <returns>An `IActionResult` containing the processing results, including the status of each item. Returns Accepted with detailed results for successful execution,
    /// BadRequest if the input array is null or empty, or Forbidden if the endpoint is disabled in the configuration.</returns>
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

    /// Re-chunks the specified RevelationItem and embeds the resulting chunks immediately.
    /// This operation retrieves the RevelationItem by its ID, processes the re-chunking logic
    /// via the underlying service, and schedules or completes the embedding task.
    /// <param name="id">The unique identifier for the RevelationItem to be re-chunked and embedded.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests and handle task interruptions gracefully.</param>
    /// <returns>An `IActionResult` representing the result of the operation. Returns an OK response with operation details upon successful processing.
    /// Returns NotFound if the RevelationItem is not found, Forbidden if the admin endpoint is disabled, and InternalServerError for other failures.</returns>
    [HttpPost("admin/rechunk/{id:guid}")]
    public async Task<IActionResult> RechunkRevelation([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var enabled = _db.GetService<IConfiguration>().GetValue<bool?>("Admin:EnableSeedingEndpoint") ?? false;
        if (!enabled)
        {
            return StatusCode(403, new { error = "Admin endpoints disabled in configuration." });
        }

        // Resolve the canonical item
#pragma warning disable CS8602
        var rev = await _db.RevelationItems.Include(r => r.Part).ThenInclude(p => p.Book)
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
#pragma warning restore CS8602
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

    /// <param name="collectionName">The name of the collection to embed chunks for. This parameter is required and cannot be null or whitespace.</param>
    /// <param name="wipe">If true, deletes the existing collection in the vector store before re-embedding.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests and gracefully terminate the embedding process if needed.</param>
    /// <returns>An `IActionResult` indicating the result of the operation. Returns `Ok` if the embedding starts successfully or completes.
    /// Returns BadRequest if the `collectionName` is invalid, Forbidden if the endpoint is disabled in the configuration,
    /// or InternalServerError if an unexpected error occurs. Returns a custom status code 499 for canceled operations.</returns>
    [HttpPost("admin/embed-collection")]
    public async Task<IActionResult> EmbedCollection([FromQuery] string collectionName,
        [FromQuery] bool wipe = false,
        CancellationToken cancellationToken = default)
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
            if (wipe)
            {
                _logger.LogWarning("Wiping collection {CollectionName} before re-embedding.", collectionName);
                try
                {
                    await _chroma.DeleteCollectionAsync(collectionName, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Ignore if collection doesn't exist, but log other errors
                    _logger.LogInformation("Attempted to wipe {CollectionName}, but it may not exist: {Message}",
                        collectionName, ex.Message);
                }
            }

            // Run the bulk embed (this will page through DB and upsert in _embeddingBatchSize)
            await _service.BatchEmbedCollectionAsync(collectionName, cancellationToken).ConfigureAwait(false);
            return Ok(new
            {
                message = wipe ? "Collection wiped and bulk embed started" : "Bulk embed started/done",
                collection = collectionName
            });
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

    /// Deletes all Chroma collections whose name starts with "session_".
    /// Uses the collection name for deletion since it works more reliably with the Chroma API.
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>An `IActionResult` with the count of deleted collections and any errors encountered.</returns>
    [HttpPost("admin/delete-session-collections")]
    public async Task<IActionResult> DeleteSessionCollections(CancellationToken cancellationToken)
    {
        var enabled = _db.GetService<IConfiguration>().GetValue<bool?>("Admin:EnableSeedingEndpoint") ?? false;
        if (!enabled)
        {
            return StatusCode(403, new { error = "Admin endpoints disabled in configuration." });
        }

        try
        {
            var collections = await _chroma.ListCollectionsAsync(cancellationToken).ConfigureAwait(false);
            var sessionCollections = collections
                .Where(c => c.Name.StartsWith("session_", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var deleted = 0;
            var errors = new List<string>();

            foreach (var col in sessionCollections)
            {
                try
                {
                    // Use the collection name for deletion as it works more reliably with the Chroma API
                    await _chroma.DeleteCollectionAsync(col.Name, cancellationToken).ConfigureAwait(false);
                    deleted++;
                    _logger.LogInformation("Deleted session collection: {CollectionName} (id={CollectionId})", col.Name,
                        col.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to delete session collection: {CollectionName}", col.Name);
                    errors.Add($"{col.Name}: {ex.Message}");
                }
            }

            return Ok(new { deleted, totalFound = sessionCollections.Count, errors });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "DeleteSessionCollections: failed");
            return StatusCode(500, new { error = "Failed to delete session collections", details = ex.Message });
        }
    }
}