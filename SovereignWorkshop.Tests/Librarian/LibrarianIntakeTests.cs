using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Tests.Factories;
using Xunit;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Tests.Factories;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian
{
    public class LibrarianIntakeTests
    {
        private const string BookJson =
            "{\"bookTitle\":\"Test Book\",\"bookPreamble\":\"Preamble\",\"parts\":[{\"partTitle\":\"Part 1\",\"partPreamble\":\"p\",\"sections\":[{\"title\":\"S1\",\"artifact\":\"A\",\"revelation\":\"R\"}]}]}";

        private static string BuildEnvelopeWithRawText(string innerJson) => $"{{ \"choices\": [ {{ \"text\": {innerJson} , \"index\": 0 }} ] }}";

        private static string BuildEnvelopeWithEscapedText(string innerJson)
        {
            var escaped = System.Text.Json.JsonSerializer.Serialize(innerJson);
            return $"{{ \"choices\": [ {{ \"text\": {escaped} , \"index\": 0 }} ] }}";
        }
        
        [Fact]
        public async Task Intake_ParsesEnvelopeWithRawText_AndReturnsAccepted()
        {
            // Arrange
            var envelope = BuildEnvelopeWithRawText(BookJson);
            var intakeReq = new IntakeRequest { SummaryCandidate = envelope };
            var controller = LibrarianControllerFactory.Create(out _, out _, out var db);

            // Act
            var result = await controller.Intake(intakeReq, CancellationToken.None);

            // Assert
            Assert.IsAssignableFrom<AcceptedResult>(result);

            var rev = await db.RevelationItems.FirstOrDefaultAsync();
            Assert.NotNull(rev);
            Assert.Contains("Book: Test Book", rev.CanonicalText);
            Assert.Contains("Part: Part 1", rev.CanonicalText);
            Assert.Contains("## S1", rev.CanonicalText);

            var chunk = await db.Chunks.FirstOrDefaultAsync();
            Assert.NotNull(chunk);
            Assert.Equal("Genesis-Memory-Core", chunk.CollectionName);
            Assert.Equal("S1", chunk.Title);
            Assert.Equal(rev.CanonicalText, chunk.Text);
        }

        [Fact]
        public async Task Intake_ParsesEnvelopeWithEscapedText_AndReturnsAccepted()
        {
            // Arrange
            var envelope = BuildEnvelopeWithEscapedText(BookJson);
            var intakeReq = new IntakeRequest { SummaryCandidate = envelope };
            var controller = LibrarianControllerFactory.Create(out _, out _, out var db);

            // Act
            var result = await controller.Intake(intakeReq, CancellationToken.None);

            // Assert
            Assert.IsAssignableFrom<AcceptedResult>(result);
            
            var rev = await db.RevelationItems.FirstOrDefaultAsync();
            Assert.NotNull(rev);
            Assert.Contains("Book: Test Book", rev.CanonicalText);
            Assert.Contains("Part: Part 1", rev.CanonicalText);
            Assert.Contains("## S1", rev.CanonicalText);

            var chunk = await db.Chunks.FirstOrDefaultAsync();
            Assert.NotNull(chunk);
            Assert.Equal("Genesis-Memory-Core", chunk.CollectionName);
            Assert.Equal("S1", chunk.Title);
            Assert.Equal(rev.CanonicalText, chunk.Text);
        }
        
        // NEW: verify UpdateCollectionCountsAsync computes and persists BookCount/ChunkCount
        [Fact]
        public async Task Repository_UpdateCollectionCounts_PersistsCounts()
        {
            // Arrange
            var repo = LibrarianRepositoryFactory.Create(out var db);

            var coll = new CollectionEntity
            {
                CollectionName = "CountsCollection",
                ExternalCollectionId = null,
                ImportedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            db.Collections.Add(coll);
            await db.SaveChangesAsync();

            // Create two books attached to this collection
            var bookA = new Book { Title = "A", CollectionEntityId = coll.Id };
            var bookB = new Book { Title = "B", CollectionEntityId = coll.Id };
            db.Books.AddRange(bookA, bookB);
            await db.SaveChangesAsync();

            // Create three chunks referencing the collection name
            var chunks = new[]
            {
                new Chunk { Id = Guid.NewGuid(), CollectionName = "CountsCollection", Text = "t1", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow, SequenceInParent = 1 },
                new Chunk { Id = Guid.NewGuid(), CollectionName = "CountsCollection", Text = "t2", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow, SequenceInParent = 1 },
                new Chunk { Id = Guid.NewGuid(), CollectionName = "CountsCollection", Text = "t3", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow, SequenceInParent = 1 }
            };
            db.Chunks.AddRange(chunks);
            await db.SaveChangesAsync();

            // Act
            await repo.UpdateCollectionCountsAsync("CountsCollection", CancellationToken.None);

            // Assert - reload collection
            var refreshed = await db.Collections.AsNoTracking().FirstOrDefaultAsync(c => c.CollectionName == "CountsCollection");
            Assert.NotNull(refreshed);
            Assert.Equal(2, refreshed.BookCount ?? 0);
            Assert.Equal(3, refreshed.ChunkCount ?? 0);
        }
    }
}