using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Server.Data;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Core.Configuration;

namespace SovereignWorkshop.Tests.Factories;

public class ChatHandlerFactory
{
    public static ChatRequestHandler CreateDefaultChatHandler(
        Mock<ILLMClient>? llmMock = null,
        Mock<ISessionRepository>? sessionRepoMock = null,
        Mock<IBackgroundTaskQueue>? bgQueueMock = null,
        Mock<IServiceProvider>? serviceProviderMock = null,
        Mock<IAttachmentProcessor>? attachmentProcessorMock = null,
        Mock<IMcpService>? mcpServiceMock = null,
        Mock<ToolRegistryService>? toolRegistryMock = null,
        IAttachmentStore? attachmentStore = null,
        ApplicationDbContext? db = null,
        Microsoft.Extensions.Logging.ILogger<ChatRequestHandler>? logger = null,
        LlmSettings? llmSettings = null,
        ILibrarianClient? librarianClient = null,
        IWeaverApiClient? weaverApiClient = null,
        FocusChainEngine? focusChainEngine = null,
        CommitPlanHandler? commitPlanHandler = null,
        IObserverHandler? observerHandler = null,
        IArtificerHandler? artificerHandler = null,
        IExecutionArchiver? executionArchiver = null,
        ISlotStateManager? slotStateManager = null
    )
    {
        var llm = llmMock?.Object ?? SharedMocks.CreateLlmClientMock().Object;
        var sessionRepo = sessionRepoMock?.Object ?? SharedMocks.CreateSessionRepositoryMock().Object;
        var bgQueue = bgQueueMock?.Object ?? SharedMocks.CreateImmediateBackgroundQueueMock().Object;
        var sp = serviceProviderMock?.Object ?? SharedMocks.CreateServiceProviderMock(new Dictionary<Type, object>
        {
            { typeof(ILibrarianClient), SharedMocks.CreateLibrarianClientMock().Object }
        }).Object;
        var attachmentProcessor = attachmentProcessorMock?.Object ?? Mock.Of<IAttachmentProcessor>();
        var attachments = attachmentStore ?? new FakeAttachmentStore();
        var mcpService = mcpServiceMock?.Object ?? Mock.Of<IMcpService>();

        var toolRegistryLogger = new NullLogger<ToolRegistryService>();
        var toolRegistry = toolRegistryMock?.Object ??
                            new ToolRegistryService(Mock.Of<IServiceScopeFactory>(), toolRegistryLogger);

        var finalLogger = logger ?? new NullLogger<ChatRequestHandler>();

        // Mock the SignalR hub so that _hub.Clients.Group(...).SendAsync(...) does not throw NullReferenceException.
        var groupClientsMock = new Mock<IClientProxy>(MockBehavior.Loose);
        groupClientsMock.Setup(g => g.SendCoreAsync(It.IsAny<string>(), It.IsAny<object[]>(), It.IsAny<System.Threading.CancellationToken>()))
            .Returns(Task.CompletedTask);

        var clientsMock = new Mock<IHubClients>(MockBehavior.Loose);
        var hubMock = new Mock<IHubContext<ChatHub>>(MockBehavior.Loose);
        hubMock.Setup(h => h.Clients).Returns(clientsMock.Object);
        clientsMock.Setup(h => h.Group(It.IsAny<string>())).Returns(groupClientsMock.Object);

        // Provide sensible default mocks for librarian & weaver clients when tests don't supply them.
        var librarianClientFinal = librarianClient ?? SharedMocks.CreateLibrarianClientMock().Object;
        var weaverClientFinal = weaverApiClient ?? SharedMocks.CreateWeaverApiClientMock().Object;

        // Default no-op instances for Phase 7 services
        var focusChainFinal = focusChainEngine ?? new FocusChainEngine(new NullLogger<FocusChainEngine>());
        var commitPlanFinal = commitPlanHandler ?? new CommitPlanHandler(llm, new NullLogger<CommitPlanHandler>(), Mock.Of<IConfiguration>());
        var observerFinal = observerHandler ?? Mock.Of<IObserverHandler>();
        var artificerFinal = artificerHandler ?? Mock.Of<IArtificerHandler>();
        var archiverFinal = executionArchiver ?? Mock.Of<IExecutionArchiver>();
        var slotStateFinal = slotStateManager ?? Mock.Of<ISlotStateManager>();
        var questionServiceFinal = Mock.Of<IQuestionService>();

        return new ChatRequestHandler(
            llm,
            finalLogger,
            sessionRepo,
            hubMock.Object,
            attachments,
            new AttachmentsOptions { BasePath = "." },
            bgQueue,
            Mock.Of<IServiceScopeFactory>(),
            db!,
            sp,
            Mock.Of<IDiagnosticsService>(),
            attachmentProcessor,
            mcpService,
            toolRegistry,
            llmSettings ?? new LlmSettings(),
            librarianClientFinal,
            weaverClientFinal,
            focusChainFinal,
            commitPlanFinal,
            observerFinal,
            artificerFinal,
            archiverFinal,
            slotStateFinal,
            questionServiceFinal
        );
    }
}