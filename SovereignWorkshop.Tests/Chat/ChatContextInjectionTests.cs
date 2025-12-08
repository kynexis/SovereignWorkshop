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

namespace SovereignWorkshop.Tests.Server;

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

        // Mock ISessionRepository
        var sessionRepoMock = new Mock<ISessionRepository>(MockBehavior.Strict);

        // GetByIdAsync returns null so the handler will call CreateAsync
        sessionRepoMock.Setup(r => r.GetByIdAsync(It.IsAny<Guid>()))
            .ReturnsAsync((SessionEntityDto?)null);

        // CreateAsync should return a SessionEntityDto constructed with the record's primary ctor
        sessionRepoMock.Setup(r => r.CreateAsync(It.IsAny<SessionInternalDto>()))
            .ReturnsAsync((SessionInternalDto dto) =>
            {
                // Use the record constructor: SessionEntityDto(Guid Id, string? Name, DateTime CreatedUtc, DateTime? UpdatedUtc, SessionInternalDto SessionData)
                return new SessionEntityDto(dto.Id, dto.Name, dto.CreatedUtc, dto.UpdatedUtc, dto);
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
                        await work(Mock.Of<IServiceProvider>(), CancellationToken.None);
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