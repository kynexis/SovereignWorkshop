
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using Serilog;
using Serilog.Extensions.Logging;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Data.Entities;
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
    public async Task StreamClientRequestAsync_WhenLibrarianReturnsSynthesizedContext_InjectsContextIntoSystemPrompt()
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

        // --- Mocks ---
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

        // The new flow: LibrarianService handles retrieval > reranking > synthesis
        // and returns a RetrieveResponse with SynthesizedContext.
        var processedContext = "[Synthesized Context]";
        var librarianMock = SharedMocks.CreateLibrarianClientMock(mock =>
        {
            mock.Setup(m => m.RetrieveAsync(It.IsAny<RetrieveRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new RetrieveResponse
                {
                    CollectionName = "test-collection",
                    SynthesizedContext = processedContext,
                    Contexts = new List<string> { "chunk1", "chunk2" }
                });
        });

        // Capture the LLMRequest to verify context injection into the system prompt.
        LLMRequest? capturedLlmRequest = null;
        var llmMock = SharedMocks.CreateLlmClientMock(mock =>
        {
            mock.Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
                .Callback<LLMRequest, CancellationToken>((req, ct) => capturedLlmRequest = req)
                .ReturnsAsync(new LLMResponse { Content = "assistant reply" });
        });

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
            attachmentProcessorMock: attachmentProcessorMock,
            attachmentStore: new FakeAttachmentStore(),
            db: appDbContext,
            logger: frameworkLogger,
            librarianClient: librarianMock.Object
        );

        // Act
        await foreach (ChatStreamItem chatStreamItem in chatHandler.StreamClientRequestAsync(clientDto, CancellationToken.None))
        {
            ChatStreamItem streamItem = chatStreamItem;
        }

        // Assert
        var logOutput = stringWriter.ToString();

        // 1. Verify the LLM request was built and the synthesized context was injected into the system prompt.
        Assert.NotNull(capturedLlmRequest);

        var systemMessage = capturedLlmRequest!.History
            .FirstOrDefault(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(m.Role, "developer", StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(systemMessage);
        var systemContent = systemMessage!.Content?.ToString() ?? string.Empty;

        // LLMRequestBuilder injects context under "### EXOGENOUS CONTEXT (Librarian)"
        Assert.Contains("EXOGENOUS CONTEXT", systemContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(processedContext, systemContent, StringComparison.OrdinalIgnoreCase);

        // 2. Verify the librarian retrieve was called with the correct collection names and synthesis enabled.
        var sessionIdStr = sessionId.ToString();
        librarianMock.Verify(m => m.RetrieveAsync(
            It.Is<RetrieveRequest>(req =>
                req.CollectionNames.Any(n => n.Contains(sessionIdStr) || n == sessionInternal.CachedCollectionName)
                && req.Query.Contains("hello")
                && req.Synthesize == true),
            It.IsAny<CancellationToken>()),
            Times.Once);

        // 3. Verify assistant message was created and persisted (not system message — context is ephemeral).
        var assistantMessages = appendedMessages
            .Where(m => string.Equals(m.SemanticRole, "Assistant", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(assistantMessages);
    }
}