using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Controllers;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Helpers;

namespace SovereignWorkshop.Tests.Factories;

public static class LibrarianControllerFactory
{
    public static LibrarianController Create(
        out Mock<ILibrarianService> serviceMock,
        out LibrarianRepository repository,
        out LibrarianDbContext dbContext,
        IChromaClient? chromaClient = null,
        ISessionSummaryService? sessionSummaryService = null) // Added
    {
        serviceMock = new Mock<ILibrarianService>(MockBehavior.Strict);
        serviceMock.Setup(s => s.EnqueueIntakeAsync(It.IsAny<SovereignWorkshop.Core.Models.Librarian.IntakeRequest>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        conn.Open(); // The connection must be opened to be used by the context.
        
        dbContext = DbTestUtils.CreateLibrarianDbContext(conn);
        repository = new LibrarianRepository(dbContext);

        var logger = new NullLogger<LibrarianController>();
        var chunkerMock = new Mock<IChunker>(MockBehavior.Loose);
        var decisionQueueMock = new Mock<IDecisionQueue>(MockBehavior.Loose);

        // This background queue executes enqueued delegates immediately on the thread pool to simulate a real worker.
        var bgQueueMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Loose);
        bgQueueMock
            .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
            .Returns<Func<CancellationToken, Task>>(d =>
            {
                _ = Task.Run(() => d(CancellationToken.None), CancellationToken.None);
                return Task.CompletedTask;
            });

        serviceMock.Setup(s => s.BatchEmbedCollectionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        serviceMock.Setup(s => s.EvaluateLayer1ForRevelationsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var finalChromaClient = chromaClient ?? new Mock<IChromaClient>().Object;
        var finalSessionSummaryService = sessionSummaryService ?? new Mock<ISessionSummaryService>().Object;
        var finalLibrarianSessionSummarizer = new Mock<ILibrarianSessionSummarizer>().Object;

        var controller = new LibrarianController(serviceMock.Object, logger, dbContext, chunkerMock.Object, repository,
            decisionQueueMock.Object, finalChromaClient, bgQueueMock.Object, finalSessionSummaryService,
            finalLibrarianSessionSummarizer);

        return controller;
    }
}