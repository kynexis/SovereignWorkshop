using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian.Archival
{
    public class LibrarianDecisionServiceTests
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

        [Fact]
        public async Task EvaluateAsync_PersistsArchivalDecision_WithChunkId()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var (revId, chunkId) = await CreateRevelationWithOptionalChunkAsync(db, includeChunk: true);

            var responseObject = new { decision = "Merge", reasoning = "Test reasoning" };
            var body = JsonSerializer.Serialize(responseObject);

            var services = new ServiceCollection();
            var inMemorySettings = new Dictionary<string, string?> { { "LlamaServer:Archivist:LibrarianModel", "test-librarian-model" } };
            
            services.AddSingleton(SharedMocks.CreateConfiguration(inMemorySettings));
            services.AddSingleton(SharedMocks.CreateHttpClientFactoryMock(body).Object);
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock().Object);
            
            var provider = services.BuildServiceProvider();
            var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<IChromaClient>();
            var vectorStore = provider.GetRequiredService<IVectorStore>();
            var env = provider.GetRequiredService<IHostEnvironment>();
            
            var svc = new LibrarianDecisionService(httpFactory, cfg, logger, repo, db, emb, chroma, vectorStore, env);

            // Act
            var res = await svc.EvaluateAsync(revId, "candidate context", null, CancellationToken.None);

            // Assert
            Assert.Equal(DecisionAction.Merge, res.Action);
            Assert.Equal("Test reasoning", res.Reasoning);

            var persisted = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.NotNull(persisted);
            Assert.Equal(res.Action.ToString(), persisted.Decision);
            Assert.Contains("\"decided_by\"", persisted.DetailsJson);
            Assert.Contains("Layer2:Librarian", persisted.DetailsJson);
            Assert.Contains("test-librarian-model", persisted.DetailsJson);
            Assert.Equal(revId, persisted.RevelationItemId);
        }
        
        [Fact]
        public async Task EvaluateAsync_PersistsArchivalDecision_WithoutChunkId()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var (revId, _) = await CreateRevelationWithOptionalChunkAsync(db, includeChunk: false);
            
            var responseObject = new { decision = "Accept", reasoning = "Reason without chunk" };
            var body = JsonSerializer.Serialize(responseObject);
            
            var services = new ServiceCollection();
            var inMemorySettings = new Dictionary<string, string?> { { "LlamaServer:Archivist:LibrarianModel", "test-librarian-model" } };

            services.AddSingleton(SharedMocks.CreateConfiguration(inMemorySettings));
            services.AddSingleton(SharedMocks.CreateHttpClientFactoryMock(body).Object);
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock().Object);

            var provider = services.BuildServiceProvider();
            var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<IChromaClient>();
            var vectorStore = provider.GetRequiredService<IVectorStore>();
            var env = provider.GetRequiredService<IHostEnvironment>();
            
            var svc = new LibrarianDecisionService(httpFactory, cfg, logger, repo, db, emb, chroma, vectorStore, env);

            // Act
            var res = await svc.EvaluateAsync(revId, "candidate context no chunk", null, CancellationToken.None);

            // Assert
            Assert.Equal(DecisionAction.Accept, res.Action);
            Assert.Equal("Reason without chunk", res.Reasoning);
            
            var persisted = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.NotNull(persisted);
            Assert.Equal(res.Action.ToString(), persisted.Decision);
            Assert.Contains("\"decided_by\"", persisted.DetailsJson);
            Assert.Contains("Layer2:Librarian", persisted.DetailsJson);
            Assert.Contains("test-librarian-model", persisted.DetailsJson);
            Assert.Equal(revId, persisted.RevelationItemId);
        }
    }
}