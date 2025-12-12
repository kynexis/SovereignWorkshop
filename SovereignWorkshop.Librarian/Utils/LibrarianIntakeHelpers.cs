using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Controllers;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;

namespace SovereignWorkshop.Librarian.Utils;

public class LibrarianIntakeHelpers
{
    private readonly LibrarianDbContext _db;
    private readonly LibrarianRepository _repo;
    private readonly IBackgroundTaskQueue _bgQueue;
    private readonly ILogger<LibrarianController> _logger;
    
    public LibrarianIntakeHelpers(LibrarianDbContext db, LibrarianRepository repo, IBackgroundTaskQueue bgQueue, ILogger<LibrarianController> logger)
    {
        _db = db;
        _repo = repo;
        _bgQueue = bgQueue;
        _logger = logger;
    }
    
    public record HelperResult(int StatusCode, object Body);
    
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

    /// <summary>
    /// Processes a structured intake of book data, handles the normalization of inputs,
    /// and enqueues background tasks for further processing. Updates or creates resources in the database accordingly.
    /// </summary>
    /// <param name="data">The data transfer object representing the structure of the book and its parts.</param>
    /// <param name="sourceId">An optional identifier of the source from which the data originates.</param>
    /// <param name="collectionName">An optional name of the collection where the book data will be categorized.</param>
    /// <param name="db">The database context instance for interacting with the database.</param>
    /// <param name="repo">The repository instance to query or persist book-related entities.</param>
    /// <param name="bgQueue">The background task queue used to enqueue long-running tasks.</param>
    /// <param name="logger">The logger instance for logging operational information and errors.</param>
    /// <param name="service">The librarian service used for business logic or additional processing needs.</param>
    /// <param name="ct">The cancellation token to propagate notifications that the operation should be canceled.</param>
    /// <returns>A result containing the HTTP status code and associated response data as a body object.</returns>
    public static async Task<HelperResult> ProcessStructuredIntakeAsync(GenesisBookDto data, string? sourceId,
            string? collectionName, LibrarianDbContext db, LibrarianRepository repo, IBackgroundTaskQueue bgQueue,
            ILogger<LibrarianController> logger, ILibrarianService service, CancellationToken ct)
    {
            // Normalize collection name fallback (use provided hint or sensible default).
            var collectionNameFinal = string.IsNullOrWhiteSpace(collectionName)
                ? "Genesis-Memory-Core"
                : collectionName.Trim();

            // A. Find/Create Book
            // We must allow multiple Books to have the same Title in the DB.
            // If any existing Book rows already share this Title, create a new Book but mark it as MergeCandidate = true.
            // Otherwise, use the repository helper to get-or-create the single canonical Book.
            Book book;
            var normalizedTitle = (data.BookTitle ?? string.Empty).Trim();
            var matchingBooks =
                await db.Books.Where(b => b.Title == normalizedTitle).ToListAsync(ct).ConfigureAwait(false);
            if (matchingBooks.Count == 0)
            {
                // No conflicts: let repository create or return the canonical Book row (existing behaviour).
                book = await repo.GetOrCreateBookByTitleAsync(normalizedTitle, ct);
            }
            else
            {
                // Conflict: create a new Book row but mark as MergeCandidate so the system can reconcile later.
                book = new Book
                {
                    Title = normalizedTitle,
                    MergeCandidate = true,
                    CreatedUtc = DateTime.UtcNow
                };
                db.Books.Add(book);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(data.BookPreamble))
            {
                book.Preamble = data.BookPreamble;
                db.Books.Update(book);
            }

            // If the structured intake provided an explicit CollectionId, or we have a collection name hint,
            // attach the Book to the corresponding CollectionEntity so Books are children of Collections.
            try
            {
                if (data is { } && data.GetType().GetProperty("CollectionId") != null)
                {
                    // Use the DTO supplied CollectionId when present (preferred)
                    var collIdProp = (Guid?)data.GetType().GetProperty("CollectionId")?.GetValue(data);
                    if (collIdProp.HasValue)
                    {
                        book.CollectionEntityId = collIdProp.Value;
                        db.Books.Update(book);
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    }
                    else
                    {
                        // Fallback: ensure a Collections row exists for the collectionNameFinal and attach it
                        var collRow = await repo.GetOrCreateCollectionRowAsync(collectionNameFinal, null, ct)
                            .ConfigureAwait(false);
                        if (collRow != null)
                        {
                            book.CollectionEntityId = collRow.Id;
                            db.Books.Update(book);
                            await db.SaveChangesAsync(ct).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception exAssignColl)
            {
                // Non-fatal: log and continue (attaching collection is best-effort)
                try
                {
                    (logger ?? throw new InvalidOperationException()).LogDebug(exAssignColl,
                        "Failed to attach CollectionEntity to Book during structured intake.");
                }
                catch
                {
                    // ignored
                }
            }

            var createdIds = new List<Guid>();

            // B. Iterate Parts
            if (data != null)
                foreach (var partDto in data.Parts)
                {
                    var part = await repo.GetOrCreatePartAsync(book.Id, partDto.PartTitle, ct);
                    if (!string.IsNullOrWhiteSpace(partDto.PartPreamble))
                    {
                        part.Preamble = partDto.PartPreamble;
                        db.Parts.Update(part);
                    }

                    // C. Iterate Sections (Revelations)
                    // Ensure we record the sequence of sections inside the part so SequenceInParent is preserved
                    var sectionIndex = 0;
                    foreach (var sect in partDto.Sections)
                    {
                        var canonicalText =
                            $"Book: {book.Title}\nPart: {part.Title}\n\n## {sect.Title}\n* **Artifact:** {sect.Artifact}\n* **Revelation:** {sect.Revelation}";

                        var rev = new RevelationItem
                        {
                            PartId = part.Id,
                            Title = sect.Title,
                            RoleHint = "Weaver-JSON",
                            CanonicalText = canonicalText
                        };

                        db.RevelationItems.Add(rev);
                        await db.SaveChangesAsync(ct); // Save to get ID

                        var chunk = new Chunk
                        {
                            Id = LibrarianGeneralHelpers.CreateDeterministicGuid(collectionNameFinal + canonicalText +
                                $"|book:{book.Id}|part:{part.Id}"),
                            RevelationItemId = rev.Id,
                            PartId = part.Id,
                            BookId = book.Id,
                            CollectionName = collectionNameFinal,
                            ChunkType = "Revelation",
                            // Preserve ordering inside the parent (section index). Increment before assigning so sequences start at 1.
                            SequenceInParent = ++sectionIndex,
                            Text = canonicalText,
                            Title = sect.Title,
                            SourceHash = LibrarianGeneralHelpers.CreateSha256HashString(canonicalText),
                            CreatedUtc = DateTime.UtcNow,
                            UpdatedUtc = DateTime.UtcNow
                        };

                        var existingChunk =
                            await db.Chunks.FindAsync(new object[] { chunk.Id }, ct).ConfigureAwait(false);
                        if (existingChunk == null)
                        {
                            db.Chunks.Add(chunk);
                        }
                        else
                        {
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

                        await db.SaveChangesAsync(ct).ConfigureAwait(false);

                        if (!createdIds.Contains(rev.Id))
                        {
                            createdIds.Add(rev.Id);
                        }
                    }
                }

            try
            {
                if (createdIds.Count > 0)
                {
                    var idsSnapshot = createdIds.ToList();
                    await bgQueue.EnqueueScopedAsync(async (sp, token) =>
                    {
                        try
                        {
                            var scopedService = sp.GetRequiredService<ILibrarianService>();
                            logger.LogInformation(
                                "ProcessStructuredIntakeAsync: starting background processing for collection {Collection}",
                                collectionName);
                            if (idsSnapshot.Count > 0)
                            {
                                logger.LogInformation(
                                    "ProcessStructuredIntakeAsync: evaluating Layer1 for {Count} created revelations",
                                    idsSnapshot.Count);
                                await scopedService
                                    .EvaluateLayer1ForRevelationsAsync(idsSnapshot, collectionName, token)
                                    .ConfigureAwait(false);
                                logger.LogInformation(
                                    "ProcessStructuredIntakeAsync: completed Layer1 evaluation for created revelations");
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            logger.LogInformation(
                                "ProcessStructuredIntakeAsync: background processing cancelled for collection {Collection}",
                                collectionName);
                        }
                        catch (Exception exBg)
                        {
                            logger.LogError(exBg,
                                "ProcessStructuredIntakeAsync: background Layer1 evaluation failed for collection {Collection}",
                                collectionName);
                        }
                    }).ConfigureAwait(false);
                }
                else
                {
                    logger.LogDebug(
                        "ProcessStructuredIntakeAsync: no new revelations created; skipping background processing for collection {Collection}",
                        collectionNameFinal);
                }

                logger.LogInformation(
                    "ProcessStructuredIntakeAsync: queued processing for collection {Collection}",
                    collectionNameFinal);
            }
            catch (Exception exEnqueue)
            {
                logger.LogError(exEnqueue,
                    "ProcessStructuredIntakeAsync: failed to enqueue processing for collection {Collection}",
                    collectionNameFinal);
                // proceed — we'll still return Accepted; embeddings can be retried via admin endpoints if needed
            }

            var body = new { message = "Structured intake processed", createdCount = createdIds.Count, book = book.Title };
            return new HelperResult(202, body);
        }

    /// <summary>
    /// Processes a flat intake request by ensuring data normalization, creating or updating relevant resources,
    /// and enqueuing the task for background processing. Associates the data with a book and its part according to
    /// the provided request details.
    /// </summary>
    /// <param name="request">The intake request containing summary, source ID, and collection information.</param>
    /// <param name="intakeThoughts">Optional feedback or notes accompanying the intake request.</param>
    /// <param name="db">The database context instance to interact with the application's database.</param>
    /// <param name="repo">The repository instance used for querying and persisting book-related data.</param>
    /// <param name="bgQueue">The background task queue for enqueuing asynchronous processing tasks.</param>
    /// <param name="logger">The logger instance for capturing logs and errors during the operation.</param>
    /// <param name="service">The librarian service responsible for handling business logic related to intake requests.</param>
    /// <param name="cancellationToken">The cancellation token to handle operation cancellation requests.</param>
    /// <returns>A result object containing the HTTP status code and the response body, which includes the unique identifier of the processed data.</returns>
    public static async Task<HelperResult> ProcessFlatIntakeAsync(IntakeRequest request, string? intakeThoughts,
        LibrarianDbContext db, LibrarianRepository repo, IBackgroundTaskQueue bgQueue,
        ILogger<LibrarianController> logger, ILibrarianService service, CancellationToken cancellationToken)
    {
        if (request == null || (string.IsNullOrWhiteSpace(request.SummaryCandidate) &&
                                string.IsNullOrWhiteSpace(request.SourceId)))
        {
            return new HelperResult(400, "Either SummaryCandidate or SourceId is required.");
        }

        var bookTitle = string.IsNullOrWhiteSpace(request.CollectionName)
            ? "Uncategorized"
            : request.CollectionName!.Trim();
        var collectionNameFinal = string.IsNullOrWhiteSpace(request.CollectionName)
            ? "Genesis-Memory-Core"
            : request.CollectionName!.Trim();

        var book = await repo.GetOrCreateBookByTitleAsync(bookTitle, cancellationToken).ConfigureAwait(false);

        // Ensure duplicated Titles are allowed: if existing rows share the Title, create a MergeCandidate book row.
        {
            var normalizedBookTitle = (bookTitle ?? string.Empty).Trim();
            var existingSameTitle = await db.Books.Where(b => b.Title == normalizedBookTitle)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (existingSameTitle.Count > 0)
            {
                // Create a new book row marked as merge candidate
                book = new Book
                {
                    Title = normalizedBookTitle,
                    MergeCandidate = true,
                    CreatedUtc = DateTime.UtcNow
                };
                db.Books.Add(book);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // no conflict — keep repository result (already assigned to book variable)
            }
        }
        
        // Attempt to attach the Book to a CollectionEntity based on the provided collectionName (best-effort).
        try
        {
            var collRow = await repo.GetOrCreateCollectionRowAsync(collectionNameFinal, null, cancellationToken)
                .ConfigureAwait(false);
            if (collRow != null)
            {
                book.CollectionEntityId = collRow.Id;
                db.Books.Update(book);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exAttach)
        {
            try
            {
                logger.LogDebug(exAttach, "Failed to attach CollectionEntity to Book during flat intake.");
            }
            catch
            {
                // Ignore
            }
        }
        
        var part = await repo.GetOrCreatePartAsync(book.Id, "Imported", cancellationToken).ConfigureAwait(false);

        RevelationItem? existing = null;
        if (!string.IsNullOrWhiteSpace(request.SourceId) && Guid.TryParse(request.SourceId, out var srcGuid))
        {
            existing = await repo.GetRevelationItemAsync(srcGuid, cancellationToken).ConfigureAwait(false);
        }

        RevelationItem rev;
        var canonical = $"Book: {book.Title}\nPart: {part.Title}\n\n{request.SummaryCandidate ?? string.Empty}";

        if (existing != null)
        {
            rev = existing;
            if (string.IsNullOrWhiteSpace(rev.CanonicalText) &&
                !string.IsNullOrWhiteSpace(request.SummaryCandidate))
            {
                rev.CanonicalText = canonical;
                db.RevelationItems.Update(rev);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            var title = MakeTitleFromText(request.SummaryCandidate ?? string.Empty);
            rev = new RevelationItem
            {
                PartId = part.Id,
                Title = title,
                RoleHint = null,
                CanonicalText = canonical
            };
            db.RevelationItems.Add(rev);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        request.SourceId = rev.Id.ToString();

        if (!string.IsNullOrWhiteSpace(intakeThoughts))
        {
            var thoughtKey = "\"initialThoughts\": " +
                             System.Text.Json.JsonSerializer.Serialize(intakeThoughts.Trim());

            if (string.IsNullOrWhiteSpace(request.MetadataJson) || request.MetadataJson.Trim() == "{}")
            {
                request.MetadataJson = "{" + thoughtKey + "}";
            }
            else
            {
                var trimmedMetadata = request.MetadataJson.Trim().TrimEnd('}');
                request.MetadataJson = trimmedMetadata + (trimmedMetadata.EndsWith('{') ? string.Empty : ",") +
                                       thoughtKey + "}";
            }
        }

        request.CollectionName = collectionNameFinal;

        // Enqueue using the passed-in service (the controller will provide ILibrarianService when calling this helper)
        await service.EnqueueIntakeAsync(request, cancellationToken).ConfigureAwait(false);

        var body = new { id = rev.Id };
        return new HelperResult(202, body);
    }

        
}