using System;
using System.Collections.Generic;
using System.IO;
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
using SovereignWorkshop.Server.Services.Agentic;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Server.Services.MCP;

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
        ICommandRouter? commandRouter = null,
        AgenticExecutor? agenticExecutor = null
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

        // Default no-op instances
        var planDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(planDir);
        var planManager = new MarkdownPlanManager(new NullLogger<MarkdownPlanManager>(), planDir);
        var focusChainFinal = focusChainEngine ?? new FocusChainEngine(new NullLogger<FocusChainEngine>(), planManager);

        // Default mock command router that returns null (falls through to normal chat)
        var commandRouterFinal = commandRouter ?? Mock.Of<ICommandRouter>(r =>
            r.TryExecuteAsync(It.IsAny<string>(), It.IsAny<CommandContext>(), It.IsAny<CancellationToken>()) == Task.FromResult<CommandResult?>(null) &&
            r.GetCommandNames() == Array.Empty<string>().AsReadOnly());

        // Default mock agentic executor
        var agenticExecutorFinal = agenticExecutor ?? new AgenticExecutor(
            llm,
            mcpService,
            toolRegistry,
            new NullLogger<AgenticExecutor>());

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
            commandRouterFinal,
            agenticExecutorFinal
        );
    }
}