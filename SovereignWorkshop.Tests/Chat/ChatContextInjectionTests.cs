using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Chat;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Tests.Factories;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Repositories;
using Xunit;

namespace SovereignWorkshop.Tests.Chat;

public class ChatContextInjectionTests
{
    [Fact]
    public async Task ProcessClientRequestAsync_WhenSynthesizerReturnsContext_PersistsSystemMessageWithContext()
    {
        // Arrange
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
            mock.Setup(r => r.GetByIdAsync(It.IsAny<Guid>())).ReturnsAsync((SessionEntityDto?)null);
            mock.Setup(r => r.CreateAsync(It.IsAny<SessionInternalDto>()))
                .ReturnsAsync(new SessionEntityDto(sessionInternal.Id, sessionInternal.Name,
                    sessionInternal.CreatedUtc, sessionInternal.UpdatedUtc, sessionInternal));
            mock.Setup(r => r.AppendMessageAsync(It.IsAny<Guid>(), It.IsAny<ServerMessage>()))
                .Callback<Guid, ServerMessage>((_, m) => appendedMessages.Add(m))
                .ReturnsAsync(true);
        });
        
        var attachmentProcessorMock = new Mock<IAttachmentProcessor>(MockBehavior.Loose);
        attachmentProcessorMock.Setup(a => a.ProcessAsync(It.IsAny<ClientRequestDto>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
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
            { typeof(Core.Clients.ILibrarianClient), librarianMock.Object }
        });

        var chatHandler = HandlerFactory.CreateDefaultChatHandler(
            llmMock: llmMock,
            sessionRepoMock: sessionRepoMock,
            bgQueueMock: bgQueueMock,
            serviceProviderMock: serviceProviderMock,
            synthMock: synthesizerMock,
            attachmentProcessorMock: attachmentProcessorMock,
            attachmentStore: new FakeAttachmentStore()
        );

        // Act
        await chatHandler.ProcessClientRequestAsync(clientDto, CancellationToken.None);

        // Assert
        var systemMessages = appendedMessages.Where(m => string.Equals(m.SemanticRole, "System", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(systemMessages);
        Assert.Contains(systemMessages, m => string.Join(" ", m.Contents.Select(c => c.Text)).Contains(processedContext));
    }
}