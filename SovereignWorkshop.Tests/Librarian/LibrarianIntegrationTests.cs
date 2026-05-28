using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Tests.Factories;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian
{
    // Integration-ish tests that exercise the Layer1 flow + ArchivalDecision persistence
    // and ensure Collections rows are created when embeddings are upserted.
    public class LibrarianIntegrationTests
    {
        [Fact]
        public async Task ProcessQueue_ExistingChunks_AutoAccept_PersistsArchivalDecision_WithChunkId()
        {
            // Arrange
            var service = LibrarianServiceFactory.Create(out var db, out _, out var queue);

            // Create Book / Part / Revelation and a pre-existing chunk for it
            var book = new Book { Id = Guid.NewGuid(), Title = "B1", CreatedUtc = DateTime.UtcNow };
            await db.Books.AddAsync(book);
            await db.SaveChangesAsync();

            var part = new Part { Id = Guid.NewGuid(), BookId = book.Id, Title = "P1", Order = 1, CreatedUtc = DateTime.UtcNow };
            await db.Parts.AddAsync(part);
            await db.SaveChangesAsync();

            var rev = new RevelationItem { Id = Guid.NewGuid(), PartId = part.Id, Title = "R1", CanonicalText = "canonical text", CreatedUtc = DateTime.UtcNow };
            await db.RevelationItems.AddAsync(rev);
            await db.SaveChangesAsync();

            var chunk = new Chunk
            {
                Id = Guid.NewGuid(),
                RevelationItemId = rev.Id,
                PartId = part.Id,
                BookId = book.Id,
                CollectionName = "TestCollection",
                ChunkType = "Revelation",
                Text = rev.CanonicalText,
                Title = "chunk title",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                Version = 1
            };
            await db.Chunks.AddAsync(chunk);
            await db.SaveChangesAsync();
            
            var intake = new IntakeRequest { SummaryCandidate = string.Empty, CollectionName = "TestCollection", SourceId = rev.Id.ToString() };
            await queue.Writer.WriteAsync(intake);

            // Act
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var processing = service.ProcessQueueAsync(cts.Token);
            
            await Task.Delay(250);

            cts.Cancel();
            try { await processing; } catch (OperationCanceledException) { /* expected */ }

            // Assert
            var ad = await db.ArchivalDecisions.AsNoTracking().FirstOrDefaultAsync(d => d.RevelationItemId == rev.Id);
            Assert.NotNull(ad);
            Assert.Equal("Accept", ad.Decision); 
            Assert.Contains("Layer1:Accept", ad.DetailsJson ?? string.Empty);
        }

        [Fact]
        public async Task UpsertChunksToChroma_Populates_CollectionsTable()
        {
            // Arrange
            var service = LibrarianServiceFactory.Create(out var db, out var repo, out _);

            var book = new Book { Id = Guid.NewGuid(), Title = "B2", CreatedUtc = DateTime.UtcNow };
            await db.Books.AddAsync(book);
            await db.SaveChangesAsync();

            var part = new Part { Id = Guid.NewGuid(), BookId = book.Id, Title = "P2", Order = 1, CreatedUtc = DateTime.UtcNow };
            await db.Parts.AddAsync(part);
            await db.SaveChangesAsync();

            var rev = new RevelationItem { Id = Guid.NewGuid(), PartId = part.Id, Title = "R2", CanonicalText = "canonical text 2", CreatedUtc = DateTime.UtcNow };
            await db.RevelationItems.AddAsync(rev);
            await db.SaveChangesAsync();

            var chunk = new Chunk
            {
                Id = Guid.NewGuid(),
                RevelationItemId = rev.Id,
                PartId = part.Id,
                BookId = book.Id,
                CollectionName = "UpsertCollection",
                ChunkType = "Revelation",
                Text = rev.CanonicalText,
                Title = "chunk title 2",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                Version = 1
            };
            await db.Chunks.AddAsync(chunk);
            await db.SaveChangesAsync();

            // Act
            await repo.AddChunksAsync(new[] { chunk });
            await service.BatchEmbedCollectionAsync("UpsertCollection", CancellationToken.None);

            // Assert
            var col = await db.Collections.FirstOrDefaultAsync(c => c.CollectionName == "UpsertCollection");
            Assert.NotNull(col);
            Assert.Equal("UpsertCollection", col.CollectionName);
            Assert.False(string.IsNullOrWhiteSpace(col.ExternalCollectionId));
        }
    }
}