using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;

namespace SovereignWorkshop.Tests.Librarian.Archival
{
    public class LibrarianDecisionServicePromptTests
    {
        [Fact]
        public async Task BuildPrompt_ReplacesTokensInExternalMd()
        {
            // Arrange
            var tempRoot = Path.Combine(Path.GetTempPath(), "librarian_prompt_test_" + Guid.NewGuid().ToString("N"));
            var docsDir = Path.Combine(tempRoot, "Docs");
            Directory.CreateDirectory(docsDir);

            var md = @"
Goal: Test prompt
Output:
{{CANONICAL}}
Matches:
{{NEIGHBORS}}
End.";
            var promptPath = Path.Combine(docsDir, "LibrarianDecisionPrompt.txt");
            await File.WriteAllTextAsync(promptPath, md);

            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var services = new ServiceCollection();
            services.AddSingleton(SharedMocks.CreateConfiguration());
            services.AddSingleton(SharedMocks.CreateHttpClientFactoryMock().Object);
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            
            var provider = services.BuildServiceProvider();
            var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<IChromaClient>();
            var vectorStore = provider.GetRequiredService<IVectorStore>();
            var env = SharedMocks.CreateHostEnvironmentMock(tempRoot).Object;

            var svc = new LibrarianDecisionService(httpFactory, cfg, logger, repo, db, emb, chroma, vectorStore, env);
            
            var method = typeof(LibrarianDecisionService).GetMethod("BuildPrompt", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string) }, null);
            Assert.NotNull(method);

            var canonical = "This is the canonical text.";
            var neighbors = "- neighbor one\n- neighbor two";

            // Act
            var promptText = (string)method.Invoke(svc, new object[] { canonical, neighbors })!;

            // Assert
            Assert.Contains(canonical, promptText);
            Assert.Contains("neighbor one", promptText);
            Assert.Contains("neighbor two", promptText);

            // Cleanup
            try { Directory.Delete(tempRoot, true); } catch { /* ignore */ }
        }
    }
}