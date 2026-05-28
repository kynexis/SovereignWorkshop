// Language: csharp
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Core.Models.Weaver;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian
{
    public class EfArchiveStoreTests
    {
        private static LibrarianDbContext CreateInMemoryLibrarianDb()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();

            var options = new DbContextOptionsBuilder<LibrarianDbContext>()
                .UseSqlite(connection)
                .Options;

            var db = new LibrarianDbContext(options);
            db.Database.EnsureCreated();
            return db;
        }

        [Fact]
        public async Task CreateArchiveVolumeAndAppendLines_PersistsVolumeAndLines()
        {
            await using var db = CreateInMemoryLibrarianDb();
            var store = new EfArchiveStore(db, new NullLogger<EfArchiveStore>());

            // Create
            var info = await store.CreateArchiveVolumeAsync("session_abc", CancellationToken.None);
            Assert.NotEqual(Guid.Empty, info.VolumeId);
            Assert.Equal("session_abc", info.ConversationId);

            // Append lines
            await store.AppendToVolumeAsync(info.VolumeId, "{\"line\":1}", CancellationToken.None);
            await store.AppendToVolumeAsync(info.VolumeId, "{\"line\":2}", CancellationToken.None);

            // Verify persisted
            var vol = await db.Set<ArchiveVolumeDto>().FirstOrDefaultAsync(v => v.Id == info.VolumeId);
            Assert.NotNull(vol);
            Assert.Equal("session_abc", vol!.ConversationId);

            var lines = await db.Set<ArchiveLineDto>().Where(l => l.VolumeId == info.VolumeId).OrderBy(l => l.Sequence).ToListAsync();
            Assert.Equal(2, lines.Count);
            Assert.Equal(1, lines[0].Sequence);
            Assert.Equal(2, lines[1].Sequence);
            Assert.False(string.IsNullOrWhiteSpace(lines[0].JsonLine));
            Assert.False(string.IsNullOrWhiteSpace(lines[1].JsonLine));
        }
    }
}