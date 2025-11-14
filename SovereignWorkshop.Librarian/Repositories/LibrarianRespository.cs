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
            await _db.Books.Include(b => b.Parts).ThenInclude(p => p.RevelationItems).FirstOrDefaultAsync(b => b.Id == id, ct);

        public async Task<RevelationItem?> GetRevelationItemAsync(Guid id, CancellationToken ct = default) =>
            await _db.RevelationItems.Include(r => r.Part).ThenInclude(p => p.Book).Include(r => r.Decisions).FirstOrDefaultAsync(r => r.Id == id, ct);

        public async Task AddRevelationItemAsync(RevelationItem item, CancellationToken ct = default)
        {
            _db.RevelationItems.Add(item);
            await _db.SaveChangesAsync(ct);
        }
    }
}