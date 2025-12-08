using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Chat;

public class ChatContextInjectionTests
{
    [Fact]
    public async Task ProcessClientRequestAsync_WhenSynthesizerReturnsContext_PersistsSystemMessageWithContext()
    {
        // Arrange

        // Prepare a minimal ClientRequestDto (use ServerMessageContentPart since MessageContentPartDto is not present)
        var clientDto = new ClientRequestDto
        {
            contents = new List<ServerMessageContentPart> { new ServerMessageContentPart("hello") },
            sessionId = Guid.NewGuid().ToString()
        };

        var sessionId = Guid.Parse(clientDto.sessionId);

        // Build a SessionInternalDto that will be wrapped by SessionEntityDto returned from CreateAsync
        var sessionInternal = new SessionInternalDto
        {
            Id = sessionId,
            Name = $"session-{DateTime.UtcNow:yyyyMMddHHmmss}",
            CreatedUtc = DateTime.UtcNow,
            Messages = new List<ServerMessage>(),
            CurrentGhostIdentity = "ghost"
        };
        
        // Ensure the session looks like it belongs to a library/collection so ChatRequestHandler will call Librarian retrieval
        sessionInternal = sessionInternal with { CollectionId = Guid.NewGuid(), CachedCollectionName = "test-collection" };
        
        // Mock ISessionRepository
        var sessionRepoMock = new Mock<ISessionRepository>(MockBehavior.Strict);

        // GetByIdAsync returns null so the handler will call CreateAsync
        sessionRepoMock.Setup(r => r.GetByIdAsync(It.IsAny<Guid>()))
            .ReturnsAsync((SessionEntityDto?)null);

        // Return the prepared sessionInternal (with CollectionId) so the handler will attempt RAG retrieval
        sessionRepoMock.Setup(r => r.CreateAsync(It.IsAny<SessionInternalDto>()))
            .ReturnsAsync(() =>
            {
                return new SessionEntityDto(sessionInternal.Id, sessionInternal.Name, sessionInternal.CreatedUtc,
                    sessionInternal.UpdatedUtc, sessionInternal);
            });

        // Capture appended messages via AppendMessageAsync
        var appendedMessages = new List<ServerMessage>();
        sessionRepoMock.Setup(r => r.AppendMessageAsync(It.IsAny<Guid>(), It.IsAny<ServerMessage>()))
            .Returns<Guid, ServerMessage>((g, m) =>
            {
                appendedMessages.Add(m);
                return Task.FromResult(true);
            });

        // Mock IAttachmentProcessor (not used)
        var attachmentProcessorMock = new Mock<IAttachmentProcessor>(MockBehavior.Loose);
        attachmentProcessorMock.Setup(a => a.ProcessAsync(It.IsAny<ClientRequestDto>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ServerMessageContentPart> { new ServerMessageContentPart("hello") });

        // Mock IContextSynthesizer to return a processed context string
        var processedContext = "[Synthesized Context]";
        var synthesizerMock = new Mock<IContextSynthesizer>(MockBehavior.Strict);
        synthesizerMock.Setup(s => s.ProcessAndInjectContextAsync(
                It.IsAny<List<string>>(),
                It.IsAny<string>(),
                It.IsAny<IReadOnlyList<ServerMessage>>(),
                It.IsAny<ModelSettings?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(processedContext);

        // Mock ILLMClient to avoid actual LLM calls; just return a simple content for assistant
        var llmMock = new Mock<ILLMClient>(MockBehavior.Loose);
        llmMock.Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse { Content = "assistant reply" });

        // Mock ILibrarianClient so ChatRequestHandler._librarianClient is non-null and RetrieveAsync returns some contexts
        var librarianMock = new Mock<Core.Clients.ILibrarianClient>(MockBehavior.Loose);
        librarianMock.Setup(l =>
                l.RetrieveAsync(It.IsAny<Core.Models.Librarian.RetrieveRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Core.Models.Librarian.RetrieveResponse
            {
                CollectionName = sessionInternal.CachedCollectionName,
                Contexts = new List<string> { "retrieved chunk 1", "retrieved chunk 2" }
            });

        // Minimal hub mock (not exercised)
        var hubMock = Mock.Of<Microsoft.AspNetCore.SignalR.IHubContext<SovereignWorkshopServer.Hubs.ChatHub>>();

        // Background queue mock that executes EnqueueScopedAsync immediately (so persistence runs)
        var bgQueueMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Loose);
        bgQueueMock
            .Setup(q => q.EnqueueScopedAsync(It.IsAny<Func<IServiceProvider, CancellationToken, Task>>()))
            .Returns<Func<IServiceProvider, CancellationToken, Task>>(work =>
            {
                // Run the scoped work immediately (fire-and-forget)
                _ = Task.Run(async () =>
                {
                    try
                    {
                        // Provide a service provider that can resolve the session repository mock (and any other needed services)
                        var scopedProvider = new Mock<IServiceProvider>(MockBehavior.Loose);
                        scopedProvider.Setup(sp => sp.GetService(typeof(ISessionRepository)))
                            .Returns(sessionRepoMock.Object);
                        // If the scoped work resolves other services from IServiceProvider, add additional Setup(...) here as needed.
                        await work(scopedProvider.Object, CancellationToken.None);
                    }
                    catch { /* swallow in test */ }
                });
                return Task.CompletedTask;
            });

        // Logger + other deps
        var logger = new NullLogger<ChatRequestHandler>();
        var attachmentStoreMock = new Mock<IAttachmentStore>(MockBehavior.Loose);
        var attachOpts = new SovereignWorkshop.Chat.Configuration.AttachmentsOptions { BasePath = "." };
        var scopeFactoryMock = new Mock<IServiceScopeFactory>(MockBehavior.Loose);
        var serviceProvider = new Mock<IServiceProvider>(MockBehavior.Loose);
        // ServiceProvider should return the mocked ILibrarianClient when ChatRequestHandler resolves it in ctor
        serviceProvider.Setup(sp => sp.GetService(typeof(Core.Clients.ILibrarianClient))).Returns(librarianMock.Object);


        // Create ChatRequestHandler instance (many dependencies mocked)
        var chatHandler = new ChatRequestHandler(
            llmMock.Object,
            logger,
            sessionRepoMock.Object,
            hubMock,
            attachmentStoreMock.Object,
            attachOpts,
            bgQueueMock.Object,
            scopeFactoryMock.Object,
            /* db */ null!, // not used in this test (null-for-tests with null-forgiving operator)
            serviceProvider.Object,
            /* contextWeaver */ Mock.Of<IContextWeaver>(),
            synthesizerMock.Object,
            /* diagnostics */ Mock.Of<IDiagnosticsService>(),
            attachmentProcessorMock.Object);

        // Act: call ProcessClientRequestAsync which should call the synthesizer and persist a system message when the synthesizer result is injected.
        var ack = await chatHandler.ProcessClientRequestAsync(clientDto, CancellationToken.None);

        // Assert: appendedMessages contains a System message with the processedContext
        var systemMessages = appendedMessages.Where(m => string.Equals(m.SemanticRole, "System", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(systemMessages);
        Assert.Contains(systemMessages, m => string.Join(" ", m.Contents.Select(c => c.Text)).Contains(processedContext));
    }
}