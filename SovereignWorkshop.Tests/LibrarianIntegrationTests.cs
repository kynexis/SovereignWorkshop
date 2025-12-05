using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using Xunit;

namespace SovereignWorkshop.Tests
{
    // Integration-ish tests that exercise the Layer1 flow + ArchivalDecision persistence
    // and ensure Collections rows are created when embeddings are upserted.
    public class LibrarianIntegrationTests
    {
        // Fake embedding provider: returns a deterministic small vector
        private class FakeEmbeddingProvider : IEmbeddingProvider
        {
            public Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType type, CancellationToken cancellationToken = default)
            {
                var list = new List<ReadOnlyMemory<float>>();
                foreach (var _ in texts) list.Add(new float[] { 0.1f, 0.2f, 0.3f }.AsMemory());
                return Task.FromResult((IReadOnlyList<ReadOnlyMemory<float>>)list);
            }
        }

        // Minimal fake ChromaClient that returns a stable collection id and empty query results.
        private class FakeChromaClient : IChromaClient
        {
            public Task<List<ChromaClient.ChromaCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default)
                => Task.FromResult(new List<ChromaClient.ChromaCollection>());

            public Task<ChromaClient.ChromaCollection?> GetOrCreateCollectionAsync(string name, CancellationToken cancellationToken = default)
                => Task.FromResult<ChromaClient.ChromaCollection?>(new ChromaClient.ChromaCollection { Id = Guid.NewGuid().ToString(), Name = name, Dimension = 3 });

            public Task UpsertEmbeddingsAsync(string collectionId, string[] ids, IReadOnlyList<float[]> embeddings, IReadOnlyList<Dictionary<string, object>> metadatas, CancellationToken cancellationToken = default)
            {
                // no-op for tests
                return Task.CompletedTask;
            }

            public Task<ChromaClient.ChromaQueryResult> GetRecordsAsync(string collectionId, string[] ids, object? where = null, int? limit = null, CancellationToken cancellationToken = default)
            {
                // Return empty result structure
                var res = new ChromaClient.ChromaQueryResult
                {
                    Ids = new List<List<string>> { new List<string>() },
                    Documents = new List<List<string>> { new List<string>() },
                    Metadatas = new List<List<Dictionary<string, object>>> { new List<Dictionary<string, object>>() },
                    Distances = new List<List<double>> { new List<double>() }
                };
                return Task.FromResult(res);
            }

            public Task<ChromaClient.ChromaQueryResult> QueryEmbeddingsAsync(string collectionId, float[] queryVec, int nResults, object? where = null, CancellationToken cancellationToken = default)
            {
                // return an "empty" result (no distances) so relevance is 0
                var res = new ChromaClient.ChromaQueryResult
                {
                    Ids = new List<List<string>> { new List<string>() },
                    Documents = new List<List<string>> { new List<string>() },
                    Metadatas = new List<List<Dictionary<string, object>>> { new List<Dictionary<string, object>>() },
                    Distances = new List<List<double>> { new List<double>() }
                };
                return Task.FromResult(res);
            }
        }

        // Simple fake vector store (unused in these tests but required by DI in decision service)
        private class FakeVectorStore : IVectorStore
        {
            public Task UpsertEmbeddingsForRevelationAsync(Guid revelationItemId, string collectionName, CancellationToken ct = default) => Task.CompletedTask;
        }

        // Helper to create in-memory sqlite DB + repo + services needed for LibrarianService
        private static (LibrarianDbContext db, LibrarianRepository repo, LibrarianService service, Channel<IntakeRequest> queue) BuildLibrarianServiceAndDeps()
        {
            var conn = new SqliteConnection("DataSource=:memory:");
            conn.Open();
            var opts = new DbContextOptionsBuilder<LibrarianDbContext>().UseSqlite(conn).Options;
            var db = new LibrarianDbContext(opts);
            db.Database.EnsureCreated();

            var repo = new LibrarianRepository(db);

            var chroma = new FakeChromaClient();
            var emb = new FakeEmbeddingProvider();
            var logger = new NullLogger<LibrarianService>();
            var cfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "Librarian:DefaultCollectionName", "TestCollection" },
                    { "Codex:MinRelevanceScore", "0.85" },
                    { "Codex:AutoAcceptThreshold", "0.3" },
                    { "Librarian:IntakeTopK", "3" }
                })
                .Build();

            var intakeQueue = Channel.CreateUnbounded<IntakeRequest>();
            var chunkerMock = new Mock<IChunker>(MockBehavior.Loose);
            var decisionQueueMock = new Mock<IDecisionQueue>(MockBehavior.Loose);

            var service = new LibrarianService(chroma, emb, logger, cfg, repo, new ChannelWrapper(intakeQueue), chunkerMock.Object, decisionQueueMock.Object);

            return (db, repo, service, intakeQueue);
        }

        // Channel wrapper adapter to satisfy IIntakeQueue used by LibrarianService
        private class ChannelWrapper : IIntakeQueue
        {
            public ChannelWrapper(Channel<IntakeRequest> c) { Writer = c.Writer; Reader = c.Reader; }
            public ChannelWriter<IntakeRequest> Writer { get; }
            public ChannelReader<IntakeRequest> Reader { get; }
        }

        [Fact]
        public async Task ProcessQueue_ExistingChunks_AutoAccept_PersistsArchivalDecision_WithChunkId()
        {
            // Arrange
            var (db, repo, service, queue) = BuildLibrarianServiceAndDeps();

            // Create Book / Part / Revelation and a pre-existing chunk for it
            var book = new Book { Id = Guid.NewGuid(), Title = "B1", CreatedUtc = DateTime.UtcNow };
            db.Books.Add(book);
            await db.SaveChangesAsync();

            var part = new Part { Id = Guid.NewGuid(), BookId = book.Id, Title = "P1", Order = 1, CreatedUtc = DateTime.UtcNow };
            db.Parts.Add(part);
            await db.SaveChangesAsync();

            var rev = new RevelationItem { Id = Guid.NewGuid(), PartId = part.Id, Title = "R1", CanonicalText = "canonical text", CreatedUtc = DateTime.UtcNow };
            db.RevelationItems.Add(rev);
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
            db.Chunks.Add(chunk);
            await db.SaveChangesAsync();

            // Enqueue an intake that references the revelation (so ProcessQueueAsync loads existing chunks)
            var intake = new IntakeRequest { SummaryCandidate = string.Empty, CollectionName = "TestCollection", SourceId = rev.Id.ToString() };
            await queue.Writer.WriteAsync(intake);

            // Act: run one iteration of ProcessQueueAsync with small cancellation token so test completes
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var processing = service.ProcessQueueAsync(cts.Token);

            // Wait a short while for processing to occur
            await Task.Delay(250);

            // Cancel and wait for graceful exit
            cts.Cancel();
            try { await processing; } catch { /* may throw on cancellation */ }

            // Assert: ArchivalDecision persisted and references the existing chunk id
            var persisted = await db.ArchivalDecisions.AsNoTracking().ToListAsync();
            Assert.NotEmpty(persisted);
            var ad = persisted.FirstOrDefault(d => d.RevelationItemId == rev.Id);
            Assert.NotNull(ad);
            Assert.Equal("Accept", ad!.Decision); // auto-accepted branch sets "Accept"
            Assert.Equal(chunk.Id, ad.ChunkId);
            Assert.Contains("Layer1:Accept", ad.DetailsJson ?? string.Empty);
        }

        [Fact]
        public async Task UpsertChunksToChroma_Populates_CollectionsTable()
        {
            // Arrange
            var (db, repo, service, queue) = BuildLibrarianServiceAndDeps();

            // Create a Book/Part/Revelation + chunk to upsert via UpsertChunksToChromaAsync
            var book = new Book { Id = Guid.NewGuid(), Title = "B2", CreatedUtc = DateTime.UtcNow };
            db.Books.Add(book);
            await db.SaveChangesAsync();

            var part = new Part { Id = Guid.NewGuid(), BookId = book.Id, Title = "P2", Order = 1, CreatedUtc = DateTime.UtcNow };
            db.Parts.Add(part);
            await db.SaveChangesAsync();

            var rev = new RevelationItem { Id = Guid.NewGuid(), PartId = part.Id, Title = "R2", CanonicalText = "canonical text 2", CreatedUtc = DateTime.UtcNow };
            db.RevelationItems.Add(rev);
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
            db.Chunks.Add(chunk);
            await db.SaveChangesAsync();

            // Act: call the (private) UpsertChunksToChromaAsync via the public helper RechunkRevelationAsync path
            // We'll call RechunkRevelationAsync which will call UpsertChunksToChromaAsync internally.
            // To ensure chunks passed to UpsertChunksToChromaAsync match ours, call Upsert through AddChunksAsync + BatchEmbedCollectionAsync.
            var persistedChunks = await repo.AddChunksAsync(new[] { chunk });
            await service.BatchEmbedCollectionAsync("UpsertCollection", CancellationToken.None);

            // Assert: Collections table has a row for "UpsertCollection"
            var col = await db.Collections.FirstOrDefaultAsync(c => c.CollectionName == "UpsertCollection");
            Assert.NotNull(col);
            Assert.Equal("UpsertCollection", col!.CollectionName);
            Assert.False(string.IsNullOrWhiteSpace(col.ExternalCollectionId));
            Assert.True(col.ImportedUtc <= DateTime.UtcNow && col.UpdatedUtc <= DateTime.UtcNow);
        }
    }
}