using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Interfaces;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using Xunit;

namespace SovereignWorkshop.Librarian.Tests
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

        [Fact]
        public async Task EvaluateAsync_PersistsArchivalDecision_WithChunkId()
        {
            // Setup in-memory sqlite EF context
            var conn = new SqliteConnection("DataSource=:memory:");
            conn.Open();
            var options = new DbContextOptionsBuilder<LibrarianDbContext>().UseSqlite(conn).Options;
            using var db = new LibrarianDbContext(options);
            db.Database.EnsureCreated();

            // create a sample RevelationItem to reference
            var rev = new RevelationItem { Id = Guid.NewGuid(), PartId = Guid.Empty, Title = "T", CanonicalText = "content", CreatedUtc = DateTime.UtcNow };
            db.RevelationItems.Add(rev);
            await db.SaveChangesAsync();

            // Build dependencies: IHttpClientFactory that returns client using FakeHandler returning JSON
            var responseObject = new { decision = "Merge", reasoning = "Test reasoning" };
            var body = JsonSerializer.Serialize(responseObject);
            var handler = new FakeHandler(body);
            var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection().Build());
            services.AddSingleton<IHttpClientFactory>(new FuncHttpClientFactory(client));
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<ILogger<LibrarianRepository>>(new NullLogger<LibrarianRepository>());
            // Register other concrete dependencies
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<ChromaClient>(sp => new FakeChroma());

            var provider = services.BuildServiceProvider();
            var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<ChromaClient>();

            var svc = new LibrarianDecisionService(httpFactory, cfg, logger, repo, db, emb, chroma);

            // Call EvaluateAsync with chunkId
            var chunkId = Guid.NewGuid();
            var res = await svc.EvaluateAsync(rev.Id, "candidate context", chunkId, CancellationToken.None);

            // Check result mapping
            Assert.Equal(DecisionAction.Merge, res.Action);
            Assert.Equal("Test reasoning", res.Reasoning);

            // Verify an ArchivalDecision row was persisted
            var persisted = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.NotNull(persisted);
            Assert.Equal(res.Action.ToString(), persisted.Decision);
            Assert.Equal(res.RawModelResponse, persisted.DetailsJson);
            Assert.Equal(rev.Id, persisted.RevelationItemId);
            Assert.Equal(chunkId, persisted.ChunkId);
        }

        // tiny IHttpClientFactory adapter for the fake HttpClient
        class FuncHttpClientFactory : IHttpClientFactory
        {
            private readonly HttpClient _client;
            public FuncHttpClientFactory(HttpClient client) { _client = client; }
            public HttpClient CreateClient(string name) => _client;
        }
    }
}