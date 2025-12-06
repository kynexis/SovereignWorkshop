using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Controllers;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using Xunit;

namespace SovereignWorkshop.Tests
{
    public class LibrarianIntakeTests
    {
        // A minimal, valid Genesis JSON body (book object)
        private const string BookJson =
            "{\"bookTitle\":\"Test Book\",\"bookPreamble\":\"Preamble\",\"parts\":[{\"partTitle\":\"Part 1\",\"partPreamble\":\"p\",\"sections\":[{\"title\":\"S1\",\"artifact\":\"A\",\"revelation\":\"R\"}]}]}";

        // Build the typical llama-server envelope with choices[0].text containing raw JSON
        private static string BuildEnvelopeWithRawText(string innerJson)
        {
            return $"{{ \"choices\": [ {{ \"text\": {JsonEscapeAsRaw(innerJson)} , \"index\": 0 }} ] }}";
        }

        // Build envelope where choices[0].text is an escaped JSON string (i.e. quoted with escapes)
        private static string BuildEnvelopeWithEscapedText(string innerJson)
        {
            // produce a JSON where text is a string value containing the JSON: e.g. "text":"{\"a\":1}"
            var escaped = System.Text.Json.JsonSerializer.Serialize(innerJson);
            return $"{{ \"choices\": [ {{ \"text\": {escaped} , \"index\": 0 }} ] }}";
        }

        // Helper to produce raw token (not quoted) for embedding JSON into the envelope
        private static string JsonEscapeAsRaw(string json) =>
            json; // already JSON; caller must ensure valid JSON string

        // Build a test controller instance using a real repository backed by an in-memory SQLite DB.
        // We still mock ILibrarianService so EnqueueIntakeAsync is controllable in tests.
        // Accept an optional ChromaClient (mock) so tests can control Chroma behaviour without network calls.
        private static LibrarianController CreateControllerWithMocks(out Mock<ILibrarianService> svcMock,
            out LibrarianRepository repo,
            out Librarian.Data.LibrarianDbContext db,
            ChromaClient? chromaClient = null)
        {
            svcMock = new Mock<ILibrarianService>(MockBehavior.Strict);
            // EnqueueIntakeAsync will be called from ProcessFlatIntakeAsync / ProcessStructuredIntakeAsync; allow it.
            svcMock.Setup(s =>
                    s.EnqueueIntakeAsync(It.IsAny<IntakeRequest>(),
                        It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Create an in-memory sqlite DbContext and real repository instance
            var conn = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
            conn.Open();
            var options =
                new DbContextOptionsBuilder<
                        Librarian.Data.LibrarianDbContext>()
                    .UseSqlite(conn)
                    .Options;
            db = new Librarian.Data.LibrarianDbContext(options);
            db.Database.EnsureCreated();

            // Use the real repository implementation (operates on the in-memory DB)
            repo = new LibrarianRepository(db);

            // For controller constructor we still need a logger, chunker and decision queue
            var logger = new NullLogger<LibrarianController>();
            var chunkerMock = new Mock<IChunker>(MockBehavior.Loose);
            var decisionQueueMock = new Mock<IDecisionQueue>(MockBehavior.Loose);

            var bgQueueMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Loose);
            // When a delegate is enqueued, run it immediately on the threadpool to simulate the background worker.
            bgQueueMock
                .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
                .Returns<Func<CancellationToken, Task>>(d =>
                {
                    // run delegate asynchronously so it doesn't block the controller call path
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await d(CancellationToken.None).ConfigureAwait(false);
                        }
                        catch
                        {
                            // swallow — tests will assert DB state / mocked calls separately
                        }
                    });

                    return Task.CompletedTask;
                });

            // Allow the service to accept batch embed and Layer1 evaluation calls (these will run in background delegate).
            svcMock.Setup(s => s.BatchEmbedCollectionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            svcMock.Setup(s => s.EvaluateLayer1ForRevelationsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // If caller didn't supply a ChromaClient, create a lightweight mock that returns empty list for collections.
            if (chromaClient == null)
            {
                var chromaMock = new Mock<IChromaClient>(MockBehavior.Strict);
                chromaMock.Setup(c => c.ListCollectionsAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new List<ChromaClient.ChromaCollection>());
                chromaClient = null; // we will pass the mock object below
                // return controller with the mock
                var controller = new LibrarianController(svcMock.Object, logger, db, chunkerMock.Object, repo,
                    decisionQueueMock.Object, chromaMock.Object, bgQueueMock.Object);
                return controller;
            }


            // If caller provided a concrete chromaClient instance, use it
            var controller2 = new LibrarianController(svcMock.Object, logger, db, chunkerMock.Object, repo,
                decisionQueueMock.Object, chromaClient!, bgQueueMock.Object);;
            return controller2;
        }


        [Fact]
        public async Task Intake_ParsesEnvelopeWithRawText_AndReturnsAccepted()
        {
            // Arrange
            var envelope = BuildEnvelopeWithRawText(BookJson);
            var intakeReq = new IntakeRequest { SummaryCandidate = envelope };

            var controller = CreateControllerWithMocks(out var svcMock, out var repoMock, out var db);

            // Act
            var result = await controller.Intake(intakeReq, CancellationToken.None);

            // Assert - Expect 202 Accepted (IActionResult -> AcceptedObjectResult or AcceptedResult)
            Assert.IsAssignableFrom<AcceptedResult>(result);

            // Verify DB state: one RevelationItem and one Chunk; canonical text contains Book + Part and equals chunk.Text
            var rev = await db.RevelationItems.FirstOrDefaultAsync();
            Assert.NotNull(rev);
            Assert.Contains("Book: Test Book", rev.CanonicalText);
            Assert.Contains("Part: Part 1", rev.CanonicalText);
            Assert.Contains("## S1", rev.CanonicalText);

            var chunk = await db.Chunks.FirstOrDefaultAsync();
            Assert.NotNull(chunk);
            Assert.Equal("Genesis-Memory-Core", chunk.CollectionName); // fallback collection
            Assert.Equal("S1", chunk.Title); // section title preserved
            Assert.Equal(rev.CanonicalText, chunk.Text); // canonical text == chunk text
        }

        [Fact]
        public async Task Intake_ParsesEnvelopeWithEscapedText_AndReturnsAccepted()
        {
            // Arrange
            var envelope = BuildEnvelopeWithEscapedText(BookJson);
            var intakeReq = new IntakeRequest { SummaryCandidate = envelope };

            var controller = CreateControllerWithMocks(out var svcMock, out var repoMock, out var db);

            // Act
            var result = await controller.Intake(intakeReq, CancellationToken.None);

            // Assert - Expect 202 Accepted
            Assert.IsAssignableFrom<AcceptedResult>(result);

            // Verify DB state: one RevelationItem and one Chunk; canonical text contains Book + Part and equals chunk.Text
            var rev = await db.RevelationItems.FirstOrDefaultAsync();
            Assert.NotNull(rev);
            Assert.Contains("Book: Test Book", rev.CanonicalText);
            Assert.Contains("Part: Part 1", rev.CanonicalText);
            Assert.Contains("## S1", rev.CanonicalText);

            var chunk = await db.Chunks.FirstOrDefaultAsync();
            Assert.NotNull(chunk);
            Assert.Equal("Genesis-Memory-Core", chunk.CollectionName); // fallback collection
            Assert.Equal("S1", chunk.Title); // section title preserved
            Assert.Equal(rev.CanonicalText, chunk.Text); // canonical text == chunk text
        }
    }
}