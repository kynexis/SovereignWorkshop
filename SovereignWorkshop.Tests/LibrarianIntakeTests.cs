using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Models.Librarian;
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
        private static LibrarianController CreateControllerWithMocks(out Mock<ILibrarianService> svcMock,
            out SovereignWorkshop.Librarian.Repositories.LibrarianRepository repo)
        {
            svcMock = new Mock<ILibrarianService>(MockBehavior.Strict);
            // EnqueueIntakeAsync will be called from ProcessFlatIntakeAsync / ProcessStructuredIntakeAsync; allow it.
            svcMock.Setup(s =>
                    s.EnqueueIntakeAsync(It.IsAny<Core.Models.Librarian.IntakeRequest>(),
                        It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Create an in-memory sqlite DbContext and real repository instance
            var conn = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
            conn.Open();
            var options =
                new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<
                        SovereignWorkshop.Librarian.Data.LibrarianDbContext>()
                    .UseSqlite(conn)
                    .Options;
            var db = new SovereignWorkshop.Librarian.Data.LibrarianDbContext(options);
            db.Database.EnsureCreated();

            // Use the real repository implementation (operates on the in-memory DB)
            repo = new SovereignWorkshop.Librarian.Repositories.LibrarianRepository(db);

            // For controller constructor we still need a logger, chunker and decision queue
            var logger = new NullLogger<LibrarianController>();
            var chunkerMock = new Mock<SovereignWorkshop.Librarian.Services.IChunker>(MockBehavior.Loose);
            var decisionQueueMock = new Mock<SovereignWorkshop.Librarian.Services.IDecisionQueue>(MockBehavior.Loose);

            // Build controller with mocked ILibrarianService and real repo
            var controller = new LibrarianController(svcMock.Object, logger, db, chunkerMock.Object, repo,
                decisionQueueMock.Object);
            return controller;
        }


        [Fact]
        public async Task Intake_ParsesEnvelopeWithRawText_AndReturnsAccepted()
        {
            // Arrange
            var envelope = BuildEnvelopeWithRawText(BookJson);
            var intakeReq = new Core.Models.Librarian.IntakeRequest { SummaryCandidate = envelope };

            var controller = CreateControllerWithMocks(out var svcMock, out var repoMock);

            // Act
            var result = await controller.Intake(intakeReq, CancellationToken.None);

            // Assert - Expect 202 Accepted (IActionResult -> AcceptedObjectResult or AcceptedResult)
            Assert.IsAssignableFrom<AcceptedResult>(result);
        }

        [Fact]
        public async Task Intake_ParsesEnvelopeWithEscapedText_AndReturnsAccepted()
        {
            // Arrange
            var envelope = BuildEnvelopeWithEscapedText(BookJson);
            var intakeReq = new Core.Models.Librarian.IntakeRequest { SummaryCandidate = envelope };

            var controller = CreateControllerWithMocks(out var svcMock, out var repoMock);

            // Act
            var result = await controller.Intake(intakeReq, CancellationToken.None);

            // Assert - Expect 202 Accepted
            Assert.IsAssignableFrom<AcceptedResult>(result);
        }
    }
}