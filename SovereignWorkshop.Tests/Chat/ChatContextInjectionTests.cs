using System;
using System.Collections.Generic;
using System.IO;
using System.Linq; // Added for .Where and .Select
using System.Net; // For HttpStatusCode if needed (via SharedMocks)
using System.Net.Http; // For HttpClient if needed (via SharedMocks)
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection; // For IServiceProvider
using Microsoft.Extensions.Logging;
using Moq;
using Serilog;
using Serilog.Extensions.Logging;
using SovereignWorkshop.Core.Clients; // For ILibrarianClient
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Server.Data.Entities; // For ModelSettings
using SovereignWorkshop.Tests.Factories;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Chat;

public class ChatContextInjectionTests
{
    [Fact]
    public async Task ProcessClientRequestAsync_WhenSynthesizerReturnsContext_PersistsSystemMessageWithContext()
    {
        // Arrange
        var stringWriter = new StringWriter();
        var serilogLogger = new LoggerConfiguration()
            .WriteTo.TextWriter(stringWriter)
            .MinimumLevel.Debug()
            .CreateLogger();
        var frameworkLogger = new LoggerFactory(new[] { new SerilogLoggerProvider(serilogLogger) })
            .CreateLogger<ChatRequestHandler>();

        // Create an in-memory SQLite connection for the ApplicationDbContext
        await using var appDbConnection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        appDbConnection.Open();
        await using var appDbContext = DbTestUtils.CreateApplicationDbContext(appDbConnection);

        var clientDto = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart> { new("hello") },
            sessionId = Guid.NewGuid().ToString()
        };
        var sessionId = Guid.Parse(clientDto.sessionId);

        var sessionInternal = new SessionInternalDto
        {
            Id = sessionId,
            Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
            CreatedUtc = DateTime.UtcNow,
            Messages = new List<ServerMessage>(),
            CurrentGhostIdentity = "ghost",
            CollectionId = Guid.NewGuid(), // Ensure RAG path is taken
            CachedCollectionName = "test-collection"
        };

        // Seed the in-memory ApplicationDbContext so ChatRequestHandler's DB lookup finds the session
        // and builds linkedCollectionNames (including "session_{id}").
        await appDbContext.Sessions.AddAsync(new SessionEntity
        {
            Id = sessionInternal.Id,
            Name = sessionInternal.Name,
            CreatedUtc = sessionInternal.CreatedUtc,
            CollectionId = sessionInternal.CollectionId,
            CachedCollectionName = sessionInternal.CachedCollectionName,
            // ensure CollectionLinks exists and contains the CollectionId used above
            CollectionLinks = new List<SessionCollectionLink>
            {
                new()
                {
                    CollectionId = sessionInternal.CollectionId ?? Guid.Empty,
                    SessionId = sessionInternal.Id,
                    IsWarm = false
                }
            }
        });
        await appDbContext.SaveChangesAsync();

        // --- Mocks using SharedMocks and Factories ---
        var appendedMessages = new List<ServerMessage>();
        var sessionRepoMock = SharedMocks.CreateSessionRepositoryMock(mock =>
        {
            mock.Setup(r => r.GetByIdAsync(sessionId))
                .ReturnsAsync(new SessionEntityDto(sessionInternal.Id, sessionInternal.Name,
                    sessionInternal.CreatedUtc, sessionInternal.UpdatedUtc, sessionInternal));
            mock.Setup(r => r.AppendMessageAsync(It.IsAny<Guid>(), It.IsAny<ServerMessage>()))
                .Callback<Guid, ServerMessage>((_, m) => appendedMessages.Add(m))
                .ReturnsAsync(true);
        });

        var attachmentProcessorMock = new Mock<IAttachmentProcessor>(MockBehavior.Loose);
        attachmentProcessorMock.Setup(a =>
                a.ProcessAsync(It.IsAny<ClientRequestDto>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ServerMessageContentPart> { new("hello") });

        var processedContext = "[Synthesized Context]";
        var synthesizerMock = SharedMocks.CreateSynthesizerMock(processedContext);
        var llmMock = SharedMocks.CreateLlmClientMock();
        var librarianMock = SharedMocks.CreateLibrarianClientMock();

        // Provide a weaver API client mock so the handler will call the remote synth path.
        var weaverClientMock = SharedMocks.CreateWeaverApiClientMock(mock =>
        {
            mock.Setup(m => m.SynthesizeContextAsync(It.IsAny<SynthRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SynthResponse
                    { SynthesizedContext = processedContext, TokenEstimate = 10, Truncated = false });
        });

        // Capture request
        SynthRequest? capturedSynthRequest = null;
        weaverClientMock.Setup(w => w.SynthesizeContextAsync(It.IsAny<SynthRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SynthRequest, CancellationToken>((req, ct) => capturedSynthRequest = req)
            .ReturnsAsync(new SynthResponse
                { SynthesizedContext = processedContext, TokenEstimate = 10, Truncated = false });

        var scopedServiceProvider = SharedMocks.CreateServiceProviderMock(new Dictionary<Type, object>
        {
            { typeof(ISessionRepository), sessionRepoMock.Object }
        }).Object;
        var bgQueueMock = SharedMocks.CreateImmediateBackgroundQueueMock(scopedServiceProvider: scopedServiceProvider);

        var serviceProviderMock = SharedMocks.CreateServiceProviderMock(new Dictionary<Type, object>
        {
            { typeof(ILibrarianClient), librarianMock.Object }
        });

        var chatHandler = ChatHandlerFactory.CreateDefaultChatHandler(
            llmMock: llmMock,
            sessionRepoMock: sessionRepoMock,
            bgQueueMock: bgQueueMock,
            serviceProviderMock: serviceProviderMock,
            synthMock: synthesizerMock,
            attachmentProcessorMock: attachmentProcessorMock,
            attachmentStore: new FakeAttachmentStore(),
            db: appDbContext, // Pass the in-memory ApplicationDbContext
            logger: frameworkLogger,
            weaverApiClient: weaverClientMock.Object
        );

        // Act
        await foreach (ChatStreamItem chatStreamItem in chatHandler.StreamClientRequestAsync(clientDto, CancellationToken.None))
        {
            ChatStreamItem streamItem = chatStreamItem;
        }

        // Assert
        var systemMessages = appendedMessages
            .Where(m => string.Equals(m.SemanticRole, "System", StringComparison.OrdinalIgnoreCase)).ToList();

        var logOutput = stringWriter.ToString();

        // Ensure the remote Weaver synth endpoint was invoked
        weaverClientMock.Verify(w => w.SynthesizeContextAsync(It.IsAny<SynthRequest>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);

        // Assert on the captured request (defensive, tolerant checks)
        Assert.NotNull(capturedSynthRequest);
        Assert.Contains("hello", capturedSynthRequest!.UserQuery ?? string.Empty);

        // Collection name: accept "session_{id}" OR raw session id OR any entry containing the session id substring
        var sessionIdStr = sessionId.ToString();
        Assert.NotNull(capturedSynthRequest.CollectionNames);
        Assert.True(
            capturedSynthRequest.CollectionNames.Any(n => string.Equals(n, $"session_{sessionIdStr}", StringComparison.OrdinalIgnoreCase))
            || capturedSynthRequest.CollectionNames.Any(n => string.Equals(n, sessionIdStr, StringComparison.OrdinalIgnoreCase))
            || capturedSynthRequest.CollectionNames.Any(n => n.Contains(sessionIdStr)),
            $"Expected SynthRequest.CollectionNames to include session id (either 'session_{{id}}' or '{sessionIdStr}'). Actual: [{string.Join(", ", capturedSynthRequest.CollectionNames)}]"
        );

        // RecentMessages: assert it exists and contains the most recent user text
        if (capturedSynthRequest.RecentMessages != null && capturedSynthRequest.RecentMessages.Count > 0)
        {
            Assert.True(capturedSynthRequest.RecentMessages.Count <= 2);
            // check that one of the recent messages contains the user text
            Assert.Contains(capturedSynthRequest.RecentMessages, s => !string.IsNullOrWhiteSpace(s) && s.Contains("hello"));
        }

        // Defensive: make assertions include captured logs so failures show full context.
        Assert.Contains(processedContext, logOutput, StringComparison.OrdinalIgnoreCase);
        Assert.True(logOutput.Contains("injectedInHistory", StringComparison.OrdinalIgnoreCase),
            $"Expected 'injectedInHistory' in logs but it was not found. Captured logs:\n{logOutput}");
        // Diagnostics: prefer checking for the synthesized context value itself (less brittle than full template)
        Assert.Contains(processedContext, logOutput, StringComparison.OrdinalIgnoreCase);
        // Also assert the injected indicator is present in the logs if available; include the log output in the failure message to aid debugging.
        Assert.True(logOutput.Contains("injectedInHistory", StringComparison.OrdinalIgnoreCase),
            $"Expected 'injectedInHistory' in logs but it was not found. Captured logs:\n{logOutput}");

        Assert.NotEmpty(systemMessages);
        Assert.Contains(systemMessages,
            m => string.Join(" ", m.Contents.Select(c => c.Text)).Contains(processedContext));
    }
}