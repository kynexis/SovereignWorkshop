using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using Xunit;

// TODO: Fix FOREIGN KEY constraint violation when saving entity changes. Deferred.
namespace SovereignWorkshop.Tests
{
    public class LibrarianDecisionServiceTests
    {
        // A simple HttpMessageHandler that returns a fixed JSON body
        class FakeHandler : HttpMessageHandler
        {
            private readonly string _body;
            public FakeHandler(string body) { _body = body; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var msg = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_body, Encoding.UTF8, "application/json")
                };
                return Task.FromResult(msg);
            }
        }
        
        // Minimal fake embedding provider that returns a constant small vector
        class FakeEmbeddingProvider : IEmbeddingProvider
        {
            public Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType type, CancellationToken cancellationToken = default)
            {
                var list = new List<ReadOnlyMemory<float>>();
                foreach (var _ in texts)
                {
                    list.Add(new float[] { 0.1f, 0.2f, 0.3f }.AsMemory());
                }
                return Task.FromResult((IReadOnlyList<ReadOnlyMemory<float>>)list);
            }
        }

        // Minimal fake ChromaClient that returns empty query results (we only need Db persistence check)
        class FakeChroma : ChromaClient
        {
            public FakeChroma() : base(new HttpClient(new FakeHandler("{}")), new NullLogger<ChromaClient>()) { }
        }
        
        // Minimal fake vector store used by tests (no-op)
        class FakeVectorStore : IVectorStore
        {
            public Task UpsertEmbeddingsForRevelationAsync(Guid revelationItemId, string collectionName, CancellationToken ct = default)
            {
                // Record or no-op for unit tests
                return Task.CompletedTask;
            }
        }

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
            // Setup in-memory sqlite EF context
            var conn = new SqliteConnection("DataSource=:memory:");
            conn.Open();
            var options = new DbContextOptionsBuilder<LibrarianDbContext>().UseSqlite(conn).Options;
            using var db = new LibrarianDbContext(options);
            db.Database.EnsureCreated();

            // create a sample RevelationItem and a Chunk (helper will persist and return IDs)
            var (revId, chunkId) = await CreateRevelationWithOptionalChunkAsync(db, includeChunk: true);

            // Build dependencies: IHttpClientFactory that returns client using FakeHandler returning JSON
            var responseObject = new { decision = "Merge", reasoning = "Test reasoning" };
            var body = JsonSerializer.Serialize(responseObject);
            var handler = new FakeHandler(body);
            var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };

            // Provide a minimal IConfiguration that contains the expected LibrarianModel key so the service does not
            // early-abort with NeedsHumanReview. The value can be any non-empty string for testing.
            var services = new ServiceCollection();
            var inMemory = new Dictionary<string, string?>
            {
                // LibrarianDecisionService looks for Ollama:Archivist:LibrarianModel (and fallbacks).
                { "LlamaServer:Archivist:LibrarianModel", "test-librarian-model" }
            };
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(inMemory).Build());
            services.AddSingleton<IHttpClientFactory>(new FuncHttpClientFactory(client));
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<ILogger<LibrarianRepository>>(new NullLogger<LibrarianRepository>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<ChromaClient>(sp => new FakeChroma());
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton<IHostEnvironment>(new HostEnvironment
                { ContentRootPath = Directory.GetCurrentDirectory() });
            
            var provider = services.BuildServiceProvider();
            var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<ChromaClient>();
            var vectorStore = provider.GetRequiredService<IVectorStore>();
            var env = provider.GetRequiredService<IHostEnvironment>();
            
            var svc = new LibrarianDecisionService(httpFactory, cfg, logger, repo, db, emb, chroma, vectorStore, env);

            // Call EvaluateAsync with chunkId
            var res = await svc.EvaluateAsync(revId, "candidate context", chunkId, CancellationToken.None);

            // Check result mapping
            Assert.Equal(DecisionAction.Merge, res.Action);
            Assert.Equal("Test reasoning", res.Reasoning);

            // Verify an ArchivalDecision row was persisted
            var persisted = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.NotNull(persisted);
            Assert.Equal(res.Action.ToString(), persisted.Decision);
            Assert.Contains("\"decided_by\"", persisted.DetailsJson);
            Assert.Contains("Layer2:Librarian", persisted.DetailsJson);
            Assert.Contains("test-librarian-model", persisted.DetailsJson);
            Assert.Equal(revId, persisted.RevelationItemId);
            Assert.Equal(chunkId, persisted.ChunkId);
        }
        
        [Fact]
        public async Task EvaluateAsync_PersistsArchivalDecision_WithoutChunkId()
        {
            // Setup in-memory sqlite EF context
            var conn = new SqliteConnection("DataSource=:memory:");
            conn.Open();
            var options = new DbContextOptionsBuilder<LibrarianDbContext>().UseSqlite(conn).Options;
            using var db = new LibrarianDbContext(options);
            db.Database.EnsureCreated();

            // create a sample RevelationItem (no chunk for this test)
            var (revId, _) = await CreateRevelationWithOptionalChunkAsync(db, includeChunk: false);

            // Build dependencies: IHttpClientFactory that returns client using FakeHandler returning JSON
            var responseObject = new { decision = "Accept", reasoning = "Reason without chunk" };
            var body = JsonSerializer.Serialize(responseObject);
            var handler = new FakeHandler(body);
            var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };

            // Provide a minimal IConfiguration that contains the expected LibrarianModel key so the service does not
            // early-abort with NeedsHumanReview. The value can be any non-empty string for testing.
            var services = new ServiceCollection();
            var inMemory = new Dictionary<string, string?>
            {
                // LibrarianDecisionService looks for Ollama:Archivist:LibrarianModel (and fallbacks).
                { "LlamaServer:Archivist:LibrarianModel", "test-librarian-model" }
            };
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(inMemory).Build());
            services.AddSingleton<IHttpClientFactory>(new FuncHttpClientFactory(client));
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<ILogger<LibrarianRepository>>(new NullLogger<LibrarianRepository>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<ChromaClient>(sp => new FakeChroma());
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton<IHostEnvironment>(new HostEnvironment { ContentRootPath = Directory.GetCurrentDirectory() });
            
            var provider = services.BuildServiceProvider();
            var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<ChromaClient>();
            var vectorStore = provider.GetRequiredService<IVectorStore>();
            var env = provider.GetRequiredService<IHostEnvironment>();
            
            var svc = new LibrarianDecisionService(httpFactory, cfg, logger, repo, db, emb, chroma, vectorStore, env);

            // Call EvaluateAsync without chunkId (null)
            var res = await svc.EvaluateAsync(revId, "candidate context no chunk", null, CancellationToken.None);

            // Check result mapping
            Assert.Equal(DecisionAction.Accept, res.Action);
            Assert.Equal("Reason without chunk", res.Reasoning);

            // Verify an ArchivalDecision row was persisted
            var persisted = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.NotNull(persisted);
            Assert.Equal(res.Action.ToString(), persisted.Decision);
            Assert.Contains("\"decided_by\"", persisted.DetailsJson);
            Assert.Contains("Layer2:Librarian", persisted.DetailsJson);
            Assert.Contains("test-librarian-model", persisted.DetailsJson);
            Assert.Equal(revId, persisted.RevelationItemId);
            Assert.Null(persisted.ChunkId);
        }

        // tiny IHttpClientFactory adapter for the fake HttpClient
        class FuncHttpClientFactory : IHttpClientFactory
        {
            private readonly HttpClient _client;

            public FuncHttpClientFactory(HttpClient client)
            {
                _client = client;
            }

            public HttpClient CreateClient(string name) => _client;
        }

        // Minimal IHostEnvironment implementation used by tests
        private class HostEnvironment : IHostEnvironment
        {
            public string EnvironmentName { get; set; } = Environments.Development;
            public string ApplicationName { get; set; } = "TestApp";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public string ContentRootPath { get; set; } = string.Empty;
        }
    }
}