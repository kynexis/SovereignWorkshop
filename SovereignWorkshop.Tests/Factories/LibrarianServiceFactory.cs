using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Channels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Chroma;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Repositories;
using SovereignWorkshop.Librarian.Services;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;

namespace SovereignWorkshop.Tests.Factories;

public static class LibrarianServiceFactory
{
    private class ChannelWrapper : IIntakeQueue
    {
        public ChannelWrapper(Channel<IntakeRequest> c) { Writer = c.Writer; Reader = c.Reader; }
        public ChannelWriter<IntakeRequest> Writer { get; }
        public ChannelReader<IntakeRequest> Reader { get; }
    }

    public static LibrarianService Create(
        out LibrarianDbContext db,
        out LibrarianRepository repo,
        out Channel<IntakeRequest> queue,
        IChromaClient? chromaClient = null,
        IEmbeddingProvider? embeddingProvider = null,
        IConfiguration? config = null,
        ILibrarianDecisionService? decisionServiceOverride = null) // <-- optional injection
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        conn.Open();
        
        db = DbTestUtils.CreateLibrarianDbContext(conn);
        repo = new LibrarianRepository(db);

        var chroma = chromaClient ?? new FakeChromaClient();
        var emb = embeddingProvider ?? new FakeEmbeddingProvider();
        var logger = new NullLogger<LibrarianService>();
        
        var cfg = config ?? SharedMocks.CreateConfiguration(new Dictionary<string, string?>
        {
            { "Librarian:DefaultCollectionName", "TestCollection" },
            { "Codex:MinRelevanceScore", "0.85" },
            { "Codex:AutoAcceptThreshold", "0.3" },
            { "Librarian:IntakeTopK", "3" }
        });

        var intakeChannel = Channel.CreateUnbounded<IntakeRequest>();
        queue = intakeChannel;
        
        var chunkerMock = new Mock<IChunker>(MockBehavior.Loose);

        // Use provided decisionServiceOverride or default fake/mock as needed in tests.
        var decisionQueueMock = new Mock<IDecisionQueue>(MockBehavior.Loose);

        var service = new LibrarianService(chroma, emb, logger, cfg, repo, new ChannelWrapper(intakeChannel), chunkerMock.Object, decisionQueueMock.Object);

        return service;
    }
}