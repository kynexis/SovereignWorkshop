using System.Net;
using System.Reflection;
using System.Text;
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

namespace SovereignWorkshop.Tests.Librarian.Archival
{
    public class LibrarianDecisionServicePromptTests
    {
        // Minimal HttpMessageHandler to satisfy IHttpClientFactory in constructor (unused for this test)
        class FakeHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var msg = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                return Task.FromResult(msg);
            }
        }

        // Minimal fake embedding provider (not used by BuildPrompt)
        class FakeEmbeddingProvider : IEmbeddingProvider
        {
            public Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(IEnumerable<string> texts, EmbeddingType embeddingType, CancellationToken cancellationToken = default)
            {
                var list = new List<ReadOnlyMemory<float>>();
                foreach (var _ in texts) list.Add(new float[] { 0.1f }.AsMemory());
                return Task.FromResult((IReadOnlyList<ReadOnlyMemory<float>>)list);
            }
        }

        // Minimal fake ChromaClient (not used by BuildPrompt)
        class FakeChroma : ChromaClient
        {
            public FakeChroma() : base(new HttpClient(new FakeHandler()), new NullLogger<ChromaClient>()) { }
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

        // Minimal IHostEnvironment implementation to point to a temp content root
        class TempHostEnvironment : IHostEnvironment
        {
            public string EnvironmentName { get; set; } = Environments.Development;
            public string ApplicationName { get; set; } = "TestApp";
            public IFileProvider ContentRootFileProvider { get; set; }
            public string ContentRootPath { get; set; }
        }

        [Fact]
        public async Task BuildPrompt_ReplacesTokensInExternalMd()
        {
            // Prepare a temporary content root with a Docs/LibrarianDecisionPrompt.txt containing tokens.
            var tempRoot = Path.Combine(Path.GetTempPath(), "librarian_prompt_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            var docsDir = Path.Combine(tempRoot, "Docs");
            Directory.CreateDirectory(docsDir);

            var md = @"
Goal: Test prompt

Output:
{{CANONICAL}}

Matches:
{{NEIGHBORS}}

End.
";
            var promptPath = Path.Combine(docsDir, "LibrarianDecisionPrompt.txt");
            await File.WriteAllTextAsync(promptPath, md);

            // Minimal in-memory DB context (we won't use it, but constructor requires it)
            var conn = new SqliteConnection("DataSource=:memory:");
            conn.Open();
            var options = new DbContextOptionsBuilder<LibrarianDbContext>().UseSqlite(conn).Options;
            using var db = new LibrarianDbContext(options);
            db.Database.EnsureCreated();

            // Provide minimal dependencies to construct the service
            var handler = new FakeHandler();
            var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection().Build());
            services.AddSingleton<IHttpClientFactory>(new FuncHttpClientFactory(client));
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<ILogger<LibrarianRepository>>(new NullLogger<LibrarianRepository>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<ChromaClient>(sp => new FakeChroma());
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            
            var provider = services.BuildServiceProvider();
            var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<ChromaClient>();
            var vectorStore = provider.GetRequiredService<IVectorStore>();

            var env = new TempHostEnvironment { ContentRootPath = tempRoot };

            // Construct the service
            var svc = new LibrarianDecisionService(httpFactory, cfg, logger, repo, db, emb, chroma, vectorStore, env);

            // Use reflection to call the private BuildPrompt(string canonical, string neighbors)
            var method = typeof(LibrarianDecisionService).GetMethod("BuildPrompt", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string) }, null);
            Assert.NotNull(method);

            var canonical = "This is the canonical text.";
            var neighbors = "- neighbor one\n- neighbor two";

            var promptText = (string)method.Invoke(svc, new object[] { canonical, neighbors })!;

            // Assert that tokens were replaced
            Assert.Contains(canonical, promptText);
            Assert.Contains("neighbor one", promptText);
            Assert.Contains("neighbor two", promptText);

            // Cleanup
            try { Directory.Delete(tempRoot, true); } catch { /* ignore */ }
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