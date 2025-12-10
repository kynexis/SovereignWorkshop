using System;
using System.Collections.Generic;
using System.IO;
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
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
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

        private static async Task<ArchivalDecision> CreateArchivalDecisionAsync(
            LibrarianDbContext db, Guid revelationItemId, string decision, string reason, Guid? chunkId = null)
        {
            var ad = new ArchivalDecision
            {
                Id = Guid.NewGuid(),
                RevelationItemId = revelationItemId,
                Decision = decision,
                Reason = reason,
                DetailsJson = "{}",
                Layer1MaxRelevance = 0.5,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                ReviewedBy = "Layer1"
            };
            db.ArchivalDecisions.Add(ad);
            await db.SaveChangesAsync();
            return ad;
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
            services.AddSingleton(SharedMocks.CreateLlmClientMock(m =>
                m.Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new LLMResponse { Content = body })
            ).Object);
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock().Object);
            
            var provider = services.BuildServiceProvider();
            var llmClient = provider.GetRequiredService<ILLMClient>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<IChromaClient>();
            var vectorStore = provider.GetRequiredService<IVectorStore>();
            var env = provider.GetRequiredService<IHostEnvironment>();
            
            var svc = new LibrarianDecisionService(llmClient, cfg, logger, repo, db, emb, chroma, vectorStore, env);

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

            // Match the LibrarianDecisionPrompt Output Format: wrap under "decision_output"
            var responseObject = new
            {
                decision_output = new
                {
                    decision = "Accept",
                    reasoning = "Reason without chunk"
                }
            };
            var body = JsonSerializer.Serialize(responseObject);
            
            var services = new ServiceCollection();
            var inMemorySettings = new Dictionary<string, string?> { { "LlamaServer:Archivist:LibrarianModel", "test-librarian-model" } };

            services.AddSingleton(SharedMocks.CreateConfiguration(inMemorySettings));
            services.AddSingleton(SharedMocks.CreateLlmClientMock(m => m
                .Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = body })
            ).Object);
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock().Object);

            var provider = services.BuildServiceProvider();
            var llmClient = provider.GetRequiredService<ILLMClient>();
            var cfg = provider.GetRequiredService<IConfiguration>();
            var logger = provider.GetRequiredService<ILogger<LibrarianDecisionService>>();
            var repo = provider.GetRequiredService<LibrarianRepository>();
            var emb = provider.GetRequiredService<IEmbeddingProvider>();
            var chroma = provider.GetRequiredService<IChromaClient>();
            var vectorStore = provider.GetRequiredService<IVectorStore>();
            var env = provider.GetRequiredService<IHostEnvironment>();
            
            var svc = new LibrarianDecisionService(llmClient, cfg, logger, repo, db, emb, chroma, vectorStore, env);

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

        [Fact]
        public async Task EvaluateAsync_NoLibrarianModelConfigured_ReturnsNeedsHumanReview()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var (revId, _) = await CreateRevelationWithOptionalChunkAsync(db);

            var services = new ServiceCollection();
            // No LibrarianModel config
            services.AddSingleton(SharedMocks.CreateConfiguration(new Dictionary<string, string?>()));
            services.AddSingleton(SharedMocks.CreateLlmClientMock().Object);            // Use a test logger to capture logs
            var logger = new ListLogger<LibrarianDecisionService>();
            services.AddSingleton<ILogger<LibrarianDecisionService>>(logger);
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock().Object);

            var provider = services.BuildServiceProvider();
            var svc = new LibrarianDecisionService(
                provider.GetRequiredService<ILLMClient>(),
                provider.GetRequiredService<IConfiguration>(),
                logger,
                provider.GetRequiredService<LibrarianRepository>(),
                db,
                provider.GetRequiredService<IEmbeddingProvider>(),
                provider.GetRequiredService<IChromaClient>(),
                provider.GetRequiredService<IVectorStore>(),
                provider.GetRequiredService<IHostEnvironment>());

            // Act
            var res = await svc.EvaluateAsync(revId, "candidate context", null, CancellationToken.None);

            // Assert
            Assert.Equal(DecisionAction.NeedsHumanReview, res.Action);
            Assert.Equal("No LibrarianModel configured.", res.Reasoning);
            Assert.Contains(logger.LogEntries, l => l.Contains("No LibrarianModel configured (checked keys). Defaulting to NeedsHumanReview."));

            // No ArchivalDecision should be persisted
            var persisted = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.Null(persisted);
        }

        [Fact]
        public async Task EvaluateAsync_EmptyModelResponse_ReturnsNeedsHumanReview()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var (revId, _) = await CreateRevelationWithOptionalChunkAsync(db);

            var services = new ServiceCollection();
            var inMemorySettings = new Dictionary<string, string?> { { "LlamaServer:Archivist:LibrarianModel", "test-model" } };

            services.AddSingleton(SharedMocks.CreateConfiguration(inMemorySettings));
            services.AddSingleton(SharedMocks.CreateLlmClientMock(m => m
                .Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = "" })
            ).Object);
            var logger = new ListLogger<LibrarianDecisionService>();
            services.AddSingleton<ILogger<LibrarianDecisionService>>(logger);
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock().Object);

            var provider = services.BuildServiceProvider();
            var svc = new LibrarianDecisionService(
                provider.GetRequiredService<ILLMClient>(),
                provider.GetRequiredService<IConfiguration>(),
                logger,
                provider.GetRequiredService<LibrarianRepository>(),
                db,
                provider.GetRequiredService<IEmbeddingProvider>(),
                provider.GetRequiredService<IChromaClient>(),
                provider.GetRequiredService<IVectorStore>(),
                provider.GetRequiredService<IHostEnvironment>());

            // Act
            var res = await svc.EvaluateAsync(revId, "candidate context", null, CancellationToken.None);

            // Assert
            Assert.Equal(DecisionAction.NeedsHumanReview, res.Action);
            Assert.Equal("Empty model response", res.Reasoning);
            Assert.Contains(logger.LogEntries, l => l.Contains("model returned empty/whitespace response"));

            var persisted = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.NotNull(persisted);
            Assert.Equal("NeedsHumanReview", persisted.Decision);
            Assert.Equal("Empty model response", persisted.Reason);
            Assert.Equal(revId, persisted.RevelationItemId);
        }

        [Fact]
        public async Task EvaluateAsync_MissingChromaContext_ReturnsNeedsHumanReview_IncrementsAbortCount()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            // Create a revelation item but ensure no chunks exist for it, or no collection name can be derived
            var (revId, _) = await CreateRevelationWithOptionalChunkAsync(db, includeChunk: false);

            var services = new ServiceCollection();
            var inMemorySettings = new Dictionary<string, string?>
            {
                { "LlamaServer:Archivist:LibrarianModel", "test-model" },
                // Force service to treat collection name as missing so it takes the abort path.
                { "Librarian:DefaultCollectionName", "" }
            };

            services.AddSingleton(SharedMocks.CreateConfiguration(inMemorySettings));
            services.AddSingleton(SharedMocks.CreateLlmClientMock().Object);            var logger = new ListLogger<LibrarianDecisionService>();
            services.AddSingleton<ILogger<LibrarianDecisionService>>(logger);
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            // Mock ChromaClient to return null for GetFirstChunkCollectionNameAsync
            var mockChromaClient = new Moq.Mock<IChromaClient>();
            services.AddSingleton<IChromaClient>(mockChromaClient.Object);
            var mockVectorStore = new Moq.Mock<IVectorStore>();
            services.AddSingleton<IVectorStore>(mockVectorStore.Object);
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock().Object);

            var provider = services.BuildServiceProvider();
            var svc = new LibrarianDecisionService(
                provider.GetRequiredService<ILLMClient>(),
                provider.GetRequiredService<IConfiguration>(),
                logger,
                provider.GetRequiredService<LibrarianRepository>(),
                db,
                provider.GetRequiredService<IEmbeddingProvider>(),
                provider.GetRequiredService<IChromaClient>(),
                provider.GetRequiredService<IVectorStore>(),
                provider.GetRequiredService<IHostEnvironment>());
            
            // Capture initial abort count
            var initialAbortCount = LibrarianDecisionService.GetMissingCollectionAbortCount();

            // Act
            var res = await svc.EvaluateAsync(revId, "candidate context", null, CancellationToken.None);

            // Assert
            Assert.Equal(DecisionAction.NeedsHumanReview, res.Action);
            Assert.Contains("Missing chunk/collection context", res.Reasoning);
            Assert.Contains(logger.LogEntries, l => l.Contains("cannot determine Chroma collection for RevelationItem"));
            
            // Verify abort count incremented
            Assert.Equal(initialAbortCount + 1, LibrarianDecisionService.GetMissingCollectionAbortCount());

            // No ArchivalDecision should be persisted
            var persisted = await db.ArchivalDecisions.FirstOrDefaultAsync();
            Assert.Null(persisted);
        }

        [Fact]
        public async Task EvaluateAsync_UpdatesExistingArchivalDecision()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var (revId, chunkId) = await CreateRevelationWithOptionalChunkAsync(db, includeChunk: true);
            var existingDecision = await CreateArchivalDecisionAsync(db, revId, "Pending", "Initial reason");

            var responseObject = new { decision = "Accept", reasoning = "Updated reason from Layer2" };
            var body = JsonSerializer.Serialize(responseObject);

            var services = new ServiceCollection();
            var inMemorySettings = new Dictionary<string, string?> { { "LlamaServer:Archivist:LibrarianModel", "test-model-layer2" } };

            services.AddSingleton(SharedMocks.CreateConfiguration(inMemorySettings));
            services.AddSingleton(SharedMocks.CreateLlmClientMock(m => m
                .Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LLMResponse { Content = body })
            ).Object);
            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();

            // Ensure ChromaClient returns a collection name so it proceeds past the "missing context" check
            var mockChromaClient = new Moq.Mock<IChromaClient>();
            mockChromaClient.Setup(c =>
                    c.GetOrCreateCollectionAsync(Moq.It.IsAny<string>(), Moq.It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChromaClient.ChromaCollection { Id = "test-collection-id", Name = "TestCollection" });
            mockChromaClient.Setup(c => c.QueryEmbeddingsAsync(Moq.It.IsAny<string>(), Moq.It.IsAny<float[]>(),
                    Moq.It.IsAny<int>(), Moq.It.IsAny<object>(), Moq.It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ChromaClient.ChromaQueryResult
                    { Distances = new List<List<double>> { new List<double> { 0.1 } } }); // Simulate some distance
            services.AddSingleton<IChromaClient>(mockChromaClient.Object);
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock().Object);

            var provider = services.BuildServiceProvider();
            var svc = new LibrarianDecisionService(
                provider.GetRequiredService<ILLMClient>(),
                provider.GetRequiredService<IConfiguration>(),
                provider.GetRequiredService<ILogger<LibrarianDecisionService>>(),
                provider.GetRequiredService<LibrarianRepository>(),
                db,
                provider.GetRequiredService<IEmbeddingProvider>(),
                provider.GetRequiredService<IChromaClient>(),
                provider.GetRequiredService<IVectorStore>(),
                provider.GetRequiredService<IHostEnvironment>());

            // Act
            var res = await svc.EvaluateAsync(revId, "candidate context", existingDecision.Id, CancellationToken.None);

            // Assert
            Assert.Equal(DecisionAction.Accept, res.Action);
            Assert.Equal("Updated reason from Layer2", res.Reasoning);

            var updatedDecision = await db.ArchivalDecisions.FirstOrDefaultAsync(ad => ad.Id == existingDecision.Id);
            Assert.NotNull(updatedDecision);
            Assert.Equal("Accept", updatedDecision.Decision);
            Assert.Equal("Updated reason from Layer2", updatedDecision.Reason);
            Assert.Contains("Layer2:Librarian", updatedDecision.DetailsJson);
            Assert.Contains("test-model-layer2", updatedDecision.DetailsJson);
            // We intentionally update UpdatedUtc on modifications; CreatedUtc remains the original creation time.
            Assert.NotNull(updatedDecision.UpdatedUtc);
            Assert.True(
                updatedDecision.UpdatedUtc > existingDecision.CreatedUtc ||
                updatedDecision.UpdatedUtc > existingDecision.UpdatedUtc,
                "UpdatedUtc should be set and later than the original timestamps.");
            Assert.Equal("Layer2", updatedDecision.ReviewedBy);

            // Verify no new decision was added
            var allDecisions = await db.ArchivalDecisions.ToListAsync();
            Assert.Single(allDecisions);
        }

        [Fact]
        public async Task EnsurePromptLoaded_PromptFileNotFound_LogsWarning()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var services = new ServiceCollection();
            var inMemorySettings = new Dictionary<string, string?> { { "Librarian:PromptPath", "NonExistentPrompt.txt" } };
            
            services.AddSingleton(SharedMocks.CreateConfiguration(inMemorySettings));
            services.AddSingleton(SharedMocks.CreateLlmClientMock().Object);            var logger = new ListLogger<LibrarianDecisionService>();
            services.AddSingleton<ILogger<LibrarianDecisionService>>(logger);
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            // Use a temporary directory for the content root
            var tempRoot = Path.Combine(Path.GetTempPath(), "librarian_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock(tempRoot).Object);

            var provider = services.BuildServiceProvider();
            var svc = new LibrarianDecisionService(
                provider.GetRequiredService<ILLMClient>(),
                provider.GetRequiredService<IConfiguration>(),
                logger,
                provider.GetRequiredService<LibrarianRepository>(),
                db,
                provider.GetRequiredService<IEmbeddingProvider>(),
                provider.GetRequiredService<IChromaClient>(),
                provider.GetRequiredService<IVectorStore>(),
                provider.GetRequiredService<IHostEnvironment>());

            // Act - use reflection to call the private method
            var method = typeof(LibrarianDecisionService).GetMethod("EnsurePromptLoaded", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            method?.Invoke(svc, null);

            // Assert
            Assert.Contains(logger.LogEntries, l => l.Contains("prompt file not found at"));

            // Cleanup
            try { Directory.Delete(tempRoot, true); } catch { /* ignore */ }
        }

        [Fact]
        public async Task EnsureGrammarLoaded_GrammarFileNotFound_LogsWarning()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var services = new ServiceCollection();
            var inMemorySettings = new Dictionary<string, string?> { { "Librarian:GrammarPath", "NonExistentGrammar.gbnf" } };
            
            services.AddSingleton(SharedMocks.CreateConfiguration(inMemorySettings));
            services.AddSingleton(SharedMocks.CreateLlmClientMock().Object);            var logger = new ListLogger<LibrarianDecisionService>();
            services.AddSingleton<ILogger<LibrarianDecisionService>>(logger);
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            // Use a temporary directory for the content root
            var tempRoot = Path.Combine(Path.GetTempPath(), "librarian_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock(tempRoot).Object);

            var provider = services.BuildServiceProvider();
            var svc = new LibrarianDecisionService(
                provider.GetRequiredService<ILLMClient>(),
                provider.GetRequiredService<IConfiguration>(),
                logger,
                provider.GetRequiredService<LibrarianRepository>(),
                db,
                provider.GetRequiredService<IEmbeddingProvider>(),
                provider.GetRequiredService<IChromaClient>(),
                provider.GetRequiredService<IVectorStore>(),
                provider.GetRequiredService<IHostEnvironment>());

            // Act - use reflection to call the private method
            var method = typeof(LibrarianDecisionService).GetMethod("EnsureGrammarLoaded", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            method?.Invoke(svc, null);

            // Assert
            Assert.Contains(logger.LogEntries, l => l.Contains("grammar file not found at"));

            // Cleanup
            try { Directory.Delete(tempRoot, true); } catch { /* ignore */ }
        }

        [Fact]
        public async Task BuildPrompt_FallbackToInline_WhenExternalFileMissing()
        {
            // Arrange
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            await using var db = DbTestUtils.CreateLibrarianDbContext(conn);

            var services = new ServiceCollection();
            // Do NOT configure Librarian:PromptPath, so it falls back to Docs/LibrarianDecisionPrompt.txt (which won't exist)
            services.AddSingleton(SharedMocks.CreateConfiguration(new Dictionary<string, string?>()));
            services.AddSingleton(SharedMocks.CreateLlmClientMock().Object);            services.AddSingleton<ILogger<LibrarianDecisionService>>(new NullLogger<LibrarianDecisionService>());
            services.AddSingleton<LibrarianRepository>(sp => new LibrarianRepository(db));
            services.AddSingleton<IEmbeddingProvider, FakeEmbeddingProvider>();
            services.AddSingleton<IChromaClient, FakeChromaClient>();
            services.AddSingleton<IVectorStore, FakeVectorStore>();
            // Use a temporary directory for the content root that does NOT contain the Docs folder
            var tempRoot = Path.Combine(Path.GetTempPath(), "librarian_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            services.AddSingleton(SharedMocks.CreateHostEnvironmentMock(tempRoot).Object);

            var provider = services.BuildServiceProvider();
            var svc = new LibrarianDecisionService(
                provider.GetRequiredService<ILLMClient>(),
                provider.GetRequiredService<IConfiguration>(),
                provider.GetRequiredService<ILogger<LibrarianDecisionService>>(),
                provider.GetRequiredService<LibrarianRepository>(),
                db,
                provider.GetRequiredService<IEmbeddingProvider>(),
                provider.GetRequiredService<IChromaClient>(),
                provider.GetRequiredService<IVectorStore>(),
                provider.GetRequiredService<IHostEnvironment>());

            var canonical = "This is canonical text.";
            var neighbors = "Neighboring contexts.";

            // Act - use reflection to call the private method
            var method = typeof(LibrarianDecisionService).GetMethod("BuildPrompt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var promptText = (string)method?.Invoke(svc, new object[] { canonical, neighbors });

            // Assert
            Assert.NotNull(promptText);
            Assert.Contains("You are the Librarian assistant.", promptText); // Part of inline fallback
            Assert.Contains("Canonical:", promptText);
            Assert.Contains(canonical, promptText);
            Assert.Contains("Nearby contexts:", promptText);
            Assert.Contains(neighbors, promptText);

            // Cleanup
            try { Directory.Delete(tempRoot, true); } catch { /* ignore */ }
        }

    }
}