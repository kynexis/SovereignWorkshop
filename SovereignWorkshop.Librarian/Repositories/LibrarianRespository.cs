using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Librarian.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Data.Entities;
using Microsoft.EntityFrameworkCore.Infrastructure;


namespace SovereignWorkshop.Librarian.Repositories
{
    public class LibrarianRepository
    {
        private readonly LibrarianDbContext _db;
        public LibrarianRepository(LibrarianDbContext db) => _db = db;

        public async Task<Book?> GetBookAsync(Guid id, CancellationToken ct = default) =>
            await _db.Books.Include(b => b.Parts).ThenInclude(p => p.RevelationItems).FirstOrDefaultAsync(b => b.Id == id, ct);

        public async Task AddRevelationItemAsync(RevelationItem item, CancellationToken ct = default)
        {
            _db.RevelationItems.Add(item);
            await _db.SaveChangesAsync(ct);
        }
        
        public async Task<RevelationItem?> GetRevelationItemAsync(Guid id, CancellationToken ct = default) =>
#pragma warning disable CS8602
            await _db.RevelationItems.Include(r => r.Part).ThenInclude(p => p.Book).Include(r => r.Decisions).Include(r => r.Chunks).FirstOrDefaultAsync(r => r.Id == id, ct);
#pragma warning restore CS8602

        // Persist an ArchivalDecision entity (small helper).
        public async Task AddArchivalDecisionAsync(ArchivalDecision? decision, CancellationToken ct = default)
        {
            if (decision == null) return;
            _db.ArchivalDecisions.Add(decision);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        // Try to find an existing pending escalation ArchivalDecision for a given RevelationItemId,
        // otherwise create one. Returns the persisted ArchivalDecision (including Id).
        // This centralizes get-or-create semantics to reduce duplicate escalation rows.
        public async Task<ArchivalDecision> GetOrCreatePendingDecisionAsync(Guid revelationItemId,
            ArchivalDecision template, CancellationToken ct = default)
        {
            // Validate input
            if (template == null) throw new ArgumentNullException(nameof(template));

            // Try to find an existing undecided/pending decision for this revelation.
            // We treat Decision == "Pending" as the sentinel for an escalation-under-review.
            var existing = await _db.ArchivalDecisions
                .FirstOrDefaultAsync(a => a.RevelationItemId == revelationItemId && a.Decision == "Pending", ct)
                .ConfigureAwait(false);

            if (existing != null)
            {
                // Optionally update details if template has extra diagnostics we want to persist/merge
                // e.g., we might want to update DetailsJson with additional keys — for now we keep existing.
                return existing;
            }

            // Insert a new row using the provided template (ensure RevelationItemId set)
            template.RevelationItemId = revelationItemId;
            _db.ArchivalDecisions.Add(template);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return template;
        }
        
        public async Task<ArchivalDecision?> GetArchivalDecisionEntityAsync(Guid id, CancellationToken ct = default)
        {
            return await _db.ArchivalDecisions.FirstOrDefaultAsync(a => a.Id == id, ct).ConfigureAwait(false);
        }
        
        // Update all Chunks related to a RevelationItem with the ArchivalDecisionId
        public async Task UpdateChunksArchivalDecisionIdAsync(Guid revelationItemId, Guid archivalDecisionId, CancellationToken ct = default)
        {
            var chunks = await _db.Chunks
                .Where(c => c.RevelationItemId == revelationItemId)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            foreach (var chunk in chunks)
            {
                chunk.ArchivalDecisionId = archivalDecisionId;
            }

            _db.Chunks.UpdateRange(chunks); // Mark all for update
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        
        public async Task UpdateChunkArchivalDecisionIdAsync(Guid chunkId, Guid archivalDecisionId, CancellationToken ct = default)
        {
            var chunk = await _db.Chunks.FirstOrDefaultAsync(c => c.Id == chunkId, ct).ConfigureAwait(false);
            if (chunk == null) return;
            chunk.ArchivalDecisionId = archivalDecisionId;
            _db.Chunks.Update(chunk);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        
        // Retrieve a single ArchivalDecision as DTO (optional helper for controllers)
        public async Task<ArchivalDecisionDto?> GetArchivalDecisionDtoAsync(Guid id, CancellationToken ct = default)
        {
            var dec = await _db.ArchivalDecisions.FindAsync(new object[] { id }, ct).ConfigureAwait(false);
            if (dec == null) return null;
            return dec.ToDto();
        }
        
        // Find or create a Collections row that maps logical collection name -> external Chroma collection id.
        // This populates the Collections table for admin/UI and can be used for FK relationships later.
        public async Task<Collection?> GetOrCreateCollectionRowAsync(string collectionName, string? externalId,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(collectionName))
                collectionName =
                    (_db.Database.ProviderName?.IndexOf("InMemory", StringComparison.OrdinalIgnoreCase) >= 0)
                        ? "default"
                        : "Unknown";
            var existing = await _db.Collections.FirstOrDefaultAsync(c => c.CollectionName == collectionName, ct)
                .ConfigureAwait(false);
            if (existing != null)
            {
                // update external id if changed
                if (existing.ExternalCollectionId != externalId)
                {
                    existing.ExternalCollectionId = externalId;
                    existing.UpdatedUtc = DateTime.UtcNow;
                    _db.Collections.Update(existing);
                    await _db.SaveChangesAsync(ct).ConfigureAwait(false);
                }
                return existing;
            }

            var row = new Collection
            {
                CollectionName = collectionName,
                ExternalCollectionId = externalId,
                ImportedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            _db.Collections.Add(row);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return row;
        }

        // Get a single chunk by id (includes related navigation for convenience)
        public async Task<Chunk?> GetChunkAsync(Guid id, CancellationToken ct = default) =>
            await _db.Chunks
                .Include(c => c.RevelationItem)
                .Include(c => c.Part)
                .Include(c => c.Book)
                .Include(c => c.ArchivalDecision)
                .FirstOrDefaultAsync(c => c.Id == id, ct);

        // Add one or more chunks and persist in a single transaction. Returns the persisted chunks.
        public async Task<List<Chunk>> AddChunksAsync(IEnumerable<Chunk> chunks, CancellationToken ct = default)
        {
            if (chunks == null) return new List<Chunk>();
            var list = chunks.ToList();
            if (list.Count == 0) return list;

            // Avoid adding chunks with IDs that already exist in the DB (idempotent behavior).
            var ids = list.Select(c => c.Id).ToList();
            var existingIds = await _db.Chunks.Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct).ConfigureAwait(false);

            var toAdd = list.Where(c => !existingIds.Contains(c.Id)).ToList();
            if (toAdd.Count > 0)
            {
                _db.Chunks.AddRange(toAdd);
                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            // Return the persisted/known set for the caller (both newly added and pre-existing)
            var persisted = await _db.Chunks.Where(c => ids.Contains(c.Id)).ToListAsync(ct).ConfigureAwait(false);
            // If some ids were not found for any reason, include them from the original list (they might be tracked)
            var missing = list.Where(c => persisted.All(p => p.Id != c.Id)).ToList();
            if (missing.Any())
            {
                // Append the missing ones (these are likely the newly added items we just added)
                persisted.AddRange(missing);
            }

            return persisted;
        }

        // Add or update chunks: if chunk exists and SourceHash differs, update text & increment version.
        // If exists and same hash -> skip. If not exists -> insert.
        public async Task<List<Chunk>> AddOrUpdateChunksAsync(IEnumerable<Chunk> candidates,
            CancellationToken ct = default)
        {
            var list = candidates?.ToList() ?? new List<Chunk>();
            if (!list.Any()) return new List<Chunk>();

            var ids = list.Select(c => c.Id).ToList();
            var existing = await _db.Chunks.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct)
                .ConfigureAwait(false);

            var toAdd = new List<Chunk>();
            var toUpdate = new List<Chunk>();

            foreach (var cand in list)
            {
                if (existing.TryGetValue(cand.Id, out var existingChunk))
                {
                    // If source hash changed, update text & version
                    if (!string.Equals(existingChunk.SourceHash ?? string.Empty, cand.SourceHash ?? string.Empty,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        existingChunk.Text = cand.Text;
                        existingChunk.Title = cand.Title;
                        existingChunk.SourceHash = cand.SourceHash;
                        existingChunk.Version = (existingChunk.Version <= 0) ? 1 : existingChunk.Version + 1;
                        existingChunk.UpdatedUtc = DateTime.UtcNow;
                        toUpdate.Add(existingChunk);
                    }
                    else
                    {
                        // identical — no action
                    }
                }
                else
                {
                    toAdd.Add(cand);
                }
            }

            if (toAdd.Any())
            {
                _db.Chunks.AddRange(toAdd);
            }

            if (toUpdate.Any() || toAdd.Any())
            {
                await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            // Return current rows for these ids
            var result = await _db.Chunks.Where(c => ids.Contains(c.Id)).ToListAsync(ct).ConfigureAwait(false);
            return result;
        }

        // Find or create book by title (case-insensitive, normalized)
        public async Task<Book> GetOrCreateBookByTitleAsync(string title, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(title)) title = "Untitled";

            // Normalize for consistent lookup: trim and collapse spaces, compare lower-case
            string Normalize(string s) => string.Join(" ", s.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            var normalized = Normalize(title);
            
            // Look up by normalized title
            var existing = await _db.Books.AsQueryable().FirstOrDefaultAsync(b => b.Title.ToLower() == normalized, ct).ConfigureAwait(false);
            if (existing != null) return existing;
            // Persist the canonical (normalized-looking) title but preserve original capitalization as provided
            var book = new Book { Title = title.Trim(), Preamble = null, CreatedUtc = DateTime.UtcNow };
            _db.Books.Add(book);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return book;
        }

         // Find or create part by title under book
         public async Task<Part> GetOrCreatePartAsync(Guid bookId, string partTitle, CancellationToken ct = default)
         {
             if (string.IsNullOrWhiteSpace(partTitle)) partTitle = "Imported";
            // Normalize comparison to be case-insensitive / whitespace-normalized
            string Normalize(string s) => string.Join(" ", s.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            var normalized = Normalize(partTitle);
            var existing = await _db.Parts.AsQueryable().FirstOrDefaultAsync(p => p.BookId == bookId && p.Title.ToLower() == normalized, ct).ConfigureAwait(false);
             if (existing != null) return existing;
             var order = (await _db.Parts.Where(p => p.BookId == bookId).CountAsync(ct).ConfigureAwait(false)) + 1;
            var part = new Part { BookId = bookId, Title = partTitle.Trim(), Order = order, CreatedUtc = DateTime.UtcNow };
             _db.Parts.Add(part);
             await _db.SaveChangesAsync(ct).ConfigureAwait(false);
             return part;
         }
         
         // Retrieve chunks for a collection in pages (ordered by CreatedUtc then SequenceInParent).
         // pageSize controls how many rows are returned per call.
         public async Task<List<Chunk>> GetChunksForCollectionAsync(string collectionName, int page, int pageSize, CancellationToken ct = default)
         {
             if (string.IsNullOrWhiteSpace(collectionName)) return new List<Chunk>();
             return await _db.Chunks
                 .Where(c => c.CollectionName == collectionName)
                 .OrderBy(c => c.CreatedUtc)
                 .ThenBy(c => c.SequenceInParent)
                 .Skip(page * pageSize)
                 .Take(pageSize)
                 .ToListAsync(ct)
                 .ConfigureAwait(false);
         }

         // Count chunks in collection (helper used for paging)
         public async Task<int> CountChunksForCollectionAsync(string collectionName, CancellationToken ct = default)
         {
             if (string.IsNullOrWhiteSpace(collectionName)) return 0;
             return await _db.Chunks.Where(c => c.CollectionName == collectionName).CountAsync(ct).ConfigureAwait(false);
         }
         
         // NEW: compute and persist BookCount and ChunkCount for a given CollectionEntity (by collectionName).
         public async Task UpdateCollectionCountsAsync(string collectionName, CancellationToken ct = default)
         {
             if (string.IsNullOrWhiteSpace(collectionName)) return;

             // compute counts
             var bookCount = await _db.Books.Where(b => b.CollectionEntityId != null && b.Collection != null && b.Collection.CollectionName == collectionName)
                 .CountAsync(ct).ConfigureAwait(false);

             var chunkCount = await _db.Chunks.Where(c => c.CollectionName == collectionName)
                 .CountAsync(ct).ConfigureAwait(false);

             // find collection row (best-effort)
             var coll = await _db.Collections.FirstOrDefaultAsync(c => c.CollectionName == collectionName, ct).ConfigureAwait(false);
             if (coll != null)
             {
                 // set concrete properties on the entity
                 coll.BookCount = bookCount;
                 coll.ChunkCount = chunkCount;
                 coll.UpdatedUtc = DateTime.UtcNow;
                 _db.Collections.Update(coll);
                 await _db.SaveChangesAsync(ct).ConfigureAwait(false);
             }
             else
             {
                 // create collection row if not present and set counts
                 var row = new Collection
                 {
                     CollectionName = collectionName,
                     ExternalCollectionId = null,
                     BookCount = bookCount,
                     ChunkCount = chunkCount,
                     ImportedUtc = DateTime.UtcNow,
                     UpdatedUtc = DateTime.UtcNow
                 };
                 _db.Collections.Add(row);
                 await _db.SaveChangesAsync(ct).ConfigureAwait(false);
             }
         }

        // NEW: returns collisions where multiple Book rows normalize to the same title.
        // Useful for diagnostics to observe when title merge/duplication occurs.
        public async Task<List<(string NormalizedTitle, List<Guid> BookIds, List<string> Titles)>> GetBookTitleCollisionsAsync(CancellationToken ct = default)
        {
            // Normalize titles consistently with GetOrCreateBookByTitleAsync normalization
            string Normalize(string s) => string.Join(" ", s.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

            // Load books from DB first, then normalize in-memory (avoids ContinueWith and keeps async/await simple)
            var rows = await _db.Books
                .AsNoTracking()
                .Select(b => new { b.Id, b.Title })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var allBooks = rows.Select(x => (Id: x.Id, Normalized: Normalize(x.Title ?? string.Empty), Original: x.Title ?? string.Empty));

            var grouped = allBooks.GroupBy(x => x.Normalized)
                .Where(g => g.Count() > 1)
                .Select(g => (NormalizedTitle: g.Key, BookIds: g.Select(x => x.Id).ToList(), Titles: g.Select(x => x.Original).Distinct().ToList()))
                .ToList();

            return grouped;
        }

        // Retrieve all chunks for a given revelation item (ordered by SequenceInParent)
        public async Task<List<Chunk>> GetChunksForRevelationAsync(Guid revelationItemId,
            CancellationToken ct = default)
        {
            return await _db.Chunks
                .Where(c => c.RevelationItemId == revelationItemId)
                .OrderBy(c => c.SequenceInParent)
                .ToListAsync(ct);
        }

        // Lightweight helper: return the CollectionName of the first chunk for a revelation (or null).
        // This avoids loading all chunk rows when only the collection name is required.
        public async Task<string?> GetFirstChunkCollectionNameAsync(Guid revelationItemId,
            CancellationToken ct = default)
        {
            return await _db.Chunks
                .Where(c => c.RevelationItemId == revelationItemId && !string.IsNullOrEmpty(c.CollectionName))
                .OrderBy(c => c.SequenceInParent)
                .Select(c => c.CollectionName)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);
        }

        // Retrieve chunks for a book (optionally filtered by chunkType)
        public async Task<List<Chunk>> GetChunksForBookAsync(Guid bookId, string? chunkType = null,
            CancellationToken ct = default)
        {
            var q = _db.Chunks.Where(c => c.BookId == bookId);
            if (!string.IsNullOrWhiteSpace(chunkType))
            {
                q = q.Where(c => c.ChunkType == chunkType);
            }

            return await q.OrderBy(c => c.SequenceInParent).ToListAsync(ct);
        }
    }
}