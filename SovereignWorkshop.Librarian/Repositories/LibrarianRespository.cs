using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Librarian.Data;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshop.Librarian.Repositories
{
    public class LibrarianRepository
    {
        private readonly LibrarianDbContext _db;
        public LibrarianRepository(LibrarianDbContext db) => _db = db;

        public async Task<Book?> GetBookAsync(Guid id, CancellationToken ct = default) =>
            await _db.Books.Include(b => b.Parts).ThenInclude(p => p.RevelationItems)
                .FirstOrDefaultAsync(b => b.Id == id, ct);

        public async Task<RevelationItem?> GetRevelationItemAsync(Guid id, CancellationToken ct = default) =>
            await _db.RevelationItems.Include(r => r.Part).ThenInclude(p => p.Book).Include(r => r.Decisions)
                .FirstOrDefaultAsync(r => r.Id == id, ct);

        public async Task AddRevelationItemAsync(RevelationItem item, CancellationToken ct = default)
        {
            _db.RevelationItems.Add(item);
            await _db.SaveChangesAsync(ct);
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

            _db.Chunks.AddRange(list);
            await _db.SaveChangesAsync(ct);
            return list;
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