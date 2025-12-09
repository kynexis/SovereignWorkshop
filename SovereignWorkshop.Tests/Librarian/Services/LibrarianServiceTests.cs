using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian.Services
{
    public class LibrarianServiceTests
    {
        // Test helper: create a RevelationItem (and optional Chunk) in the provided DbContext.
        // Returns (revelationId, chunkId) where chunkId is null if no chunk was requested.
        private static async Task<(Guid revelationId, Guid? chunkId)> CreateRevelationWithOptionalChunkAsync(
            LibrarianDbContext db, bool includeChunk = false)
        {
            // Ensure there is a Book and Part to satisfy FK constraints
            var book = new Book
            {
                Id = Guid.NewGuid(),
                Title = "TestBook",
                Preamble = "preamble"
            };
            db.Books.Add(book);
            await db.SaveChangesAsync();

            var part = new Part
            {
                Id = Guid.NewGuid(),
                BookId = book.Id,
                Title = "TestPart",
                Order = 0
            };
            db.Parts.Add(part);
            await db.SaveChangesAsync();

            var rev = new RevelationItem
            {
                Id = Guid.NewGuid(),
                PartId = part.Id, // use a valid PartId to avoid FK constraint failures
                Title = "TestRev",
                CanonicalText = "test canonical",
                CreatedUtc = DateTime.UtcNow
            };
            db.RevelationItems.Add(rev);
            await db.SaveChangesAsync();

            if (!includeChunk) return (rev.Id, null);

            var chunkId = Guid.NewGuid();
            var chunk = new Chunk
            {
                Id = chunkId,
                RevelationItemId = rev.Id,
                RevelationItem = rev,
                PartId = part.Id,
                BookId = book.Id,
                Text = "chunk text",
                Title = "chunk title",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                CollectionName = "TestCollection",
                Version = 1
            };
            db.Chunks.Add(chunk);
            await db.SaveChangesAsync();
            return (rev.Id, chunkId);
        }

        private LibrarianService CreateService(LibrarianDbContext db,
            ILogger<LibrarianService> logger,
            IChromaClient? chromaClient = null,
            IEmbeddingProvider? embeddingProvider = null,
            IConfiguration? configuration = null,
            LibrarianRepository? repository = null,
            IIntakeQueue? intakeQueue = null,
            IChunker? chunker = null,
            IDecisionQueue? decisionQueue = null)
        {
            configuration ??= SharedMocks.CreateConfiguration(new Dictionary<string, string?>());
            repository ??= new LibrarianRepository(db);
            intakeQueue ??= new IntakeQueue();
            chunker ??= new Chunker();
            decisionQueue ??= new DecisionQueue(10);
            chromaClient ??= new FakeChromaClient();
            embeddingProvider ??= new FakeEmbeddingProvider();

            return new LibrarianService(chromaClient, embeddingProvider, logger, configuration, repository, intakeQueue, chunker, decisionQueue);
        }

        [Fact]
        public async Task WarmCollectionCacheAsync_EmptyCollections_LogsInfo()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var logger = new ListLogger<LibrarianService>();
            var mockChromaClient = new Moq.Mock<IChromaClient>();
            mockChromaClient.Setup(c => c.ListCollectionsAsync(Moq.It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<ChromaClient.ChromaCollection>()); // Return empty list

            var service = CreateService(db, logger, chromaClient: mockChromaClient.Object);

            // Act
            await service.WarmCollectionCacheAsync();

            // Assert
            Assert.Contains(logger.LogEntries, l => l.Contains("No Chroma collections found while warming cache."));
        }

        [Fact]
        public async Task RechunkRevelationAsync_RevelationNotFound_LogsWarning()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var logger = new ListLogger<LibrarianService>();
            var service = CreateService(db, logger);
            var nonExistentRevId = Guid.NewGuid();

            // Act
            await service.RechunkRevelationAsync(nonExistentRevId);

            // Assert
            Assert.Contains(logger.LogEntries, l => l.Contains($"RechunkRevelationAsync: RevelationItem {nonExistentRevId} not found."));
        }

        [Fact]
        public async Task ProcessQueueAsync_NullIntakeRequest_LogsWarning_Continues()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var logger = new ListLogger<LibrarianService>();
            var intakeQueue = new IntakeQueue();
            var service = CreateService(db, logger, intakeQueue: intakeQueue);

            // Enqueue a null request
            await intakeQueue.Writer.WriteAsync(null);

            // Act
            // Start the processing, but cancel after a short delay to prevent indefinite waiting
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var processTask = service.ProcessQueueAsync(cts.Token);
            
            // Wait for the task to complete or be cancelled
            try
            {
                await processTask;
            }
            catch (OperationCanceledException)
            {
                // Expected if cancellation token is triggered
            }

            // Assert
            Assert.Contains(logger.LogEntries, l => l.Contains("ProcessQueueAsync: dequeued a null IntakeRequest; skipping."));
        }

        [Fact]
        public async Task ProcessQueueAsync_RevelationNotFound_FallsBackToSummaryCandidate()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var logger = new ListLogger<LibrarianService>();
            var intakeQueue = new IntakeQueue();
            var embeddingProvider = new FakeEmbeddingProvider(); // To ensure embeddings are generated
            var service = CreateService(db, logger, intakeQueue: intakeQueue, embeddingProvider: embeddingProvider);

            var nonExistentRevId = Guid.NewGuid();
            var summaryCandidate = "This is a summary candidate text.";
            var intakeRequest = new IntakeRequest
            {
                SourceId = nonExistentRevId.ToString(),
                SummaryCandidate = summaryCandidate,
                CollectionName = "TestCollection"
            };
            await intakeQueue.Writer.WriteAsync(intakeRequest);

            // Act
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var processTask = service.ProcessQueueAsync(cts.Token);

            try
            {
                await processTask;
            }
            catch (OperationCanceledException) { }

            // Assert
            Assert.Contains(logger.LogEntries, l => l.Contains($"ProcessQueueAsync: failed to load RevelationItem {nonExistentRevId}; falling back to SummaryCandidate."));
            // Verify that an ArchivalDecision is persisted with the SummaryCandidate content
            var ad = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.NotNull(ad);
            Assert.Equal(nonExistentRevId, ad.RevelationItemId);
            Assert.Contains("Layer1 auto-accept", ad.Reason); // Auto-accepts if no similar item found
        }
        
        [Fact]
        public async Task ProcessQueueAsync_DeterministicChunkCreated_WhenNoExistingChunks()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var logger = new ListLogger<LibrarianService>();
            var intakeQueue = new IntakeQueue();
            var embeddingProvider = new FakeEmbeddingProvider();
            var chunker = new Chunker();
            var service = CreateService(db, logger, intakeQueue: intakeQueue, embeddingProvider: embeddingProvider, chunker: chunker);

            var (revId, _) = await CreateRevelationWithOptionalChunkAsync(db, includeChunk: false); // Ensure no initial chunks
            var canonicalText = "This is the canonical text for deterministic chunking.";
            var intakeRequest = new IntakeRequest
            {
                SourceId = revId.ToString(),
                SummaryCandidate = canonicalText,
                CollectionName = "DeterministicCollection"
            };
            await intakeQueue.Writer.WriteAsync(intakeRequest);

            // Act
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var processTask = service.ProcessQueueAsync(cts.Token);
            try
            {
                await processTask;
            }
            catch (OperationCanceledException) { }

            // Assert
            var chunks = await db.Chunks.Where(c => c.RevelationItemId == revId).ToListAsync();
            Assert.Single(chunks); // One chunk should be created
            Assert.Equal("DeterministicCollection", chunks.First().CollectionName);
            Assert.Equal(canonicalText, chunks.First().Text);
            
            // Verify ArchivalDecision created
            var ad = await db.ArchivalDecisions.FirstOrDefaultAsync(d => d.RevelationItemId == revId);
            Assert.NotNull(ad);
            Assert.Equal("Accept", ad.Decision);
            Assert.Contains("Layer1 auto-accept", ad.Reason);
            
            // Verify that the chunk's ArchivalDecisionId is linked
            Assert.Equal(ad.Id, chunks.First().ArchivalDecisionId);

            // Re-enqueue same item, should not create new chunk or decision if idempotent
            await intakeQueue.Writer.WriteAsync(intakeRequest);
            using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var processTask2 = service.ProcessQueueAsync(cts2.Token);
            try
            {
                await processTask2;
            }
            catch (OperationCanceledException) { }
            
            var chunksAfterReenqueue = await db.Chunks.Where(c => c.RevelationItemId == revId).ToListAsync();
            Assert.Single(chunksAfterReenqueue); // Still only one chunk
            var decisionsAfterReenqueue = await db.ArchivalDecisions.Where(d => d.RevelationItemId == revId).ToListAsync();
            Assert.Single(decisionsAfterReenqueue); // Still only one decision
        }
    }
}
