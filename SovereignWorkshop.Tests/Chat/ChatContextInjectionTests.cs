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
using SovereignWorkshop.Core.Models.LLM; // For ModelSettings
using SovereignWorkshop.Tests.Factories;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Interfaces;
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
            logger: frameworkLogger
        );

        // Act
        await chatHandler.ProcessClientRequestAsync(clientDto, CancellationToken.None);

        // Assert
        var systemMessages = appendedMessages
            .Where(m => string.Equals(m.SemanticRole, "System", StringComparison.OrdinalIgnoreCase)).ToList();

        var logOutput = stringWriter.ToString();
        // Ensure the synthesizer mock was actually invoked (diagnostic)
        synthesizerMock.Verify(s => s.ProcessAndInjectContextAsync(
            It.IsAny<List<string>>(),
            It.IsAny<IEnumerable<string>>(),
            It.IsAny<string>(),
            It.IsAny<IReadOnlyList<ServerMessage>>(),
            It.IsAny<Guid>(), // New parameter
            It.IsAny<List<string>>(), // New parameter
            It.IsAny<ModelSettings?>(),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);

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