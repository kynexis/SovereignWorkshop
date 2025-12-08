using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshopServer.Hubs;
using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Services;

namespace SovereignWorkshop.Tests.Factories;

public class HandlerFactory
{
    public static ChatRequestHandler CreateDefaultChatHandler(
        Mock<ILLMClient>? llmMock = null,
        Mock<ISessionRepository>? sessionRepoMock = null,
        Mock<IBackgroundTaskQueue>? bgQueueMock = null,
        Mock<IServiceProvider>? serviceProviderMock = null,
        Mock<IContextSynthesizer>? synthMock = null)
    {
        var llm = llmMock?.Object ?? new Mock<ILLMClient>().Object;
        var sessionRepo = sessionRepoMock?.Object ?? SharedMocks.CreateSessionRepositoryMock().Object;
        var bgQueue = bgQueueMock?.Object ?? SharedMocks.CreateImmediateBackgroundQueueMock().Object;
        var sp = serviceProviderMock?.Object ?? SharedMocks.CreateServiceProviderMock(new Dictionary<Type,object>
        {
            { typeof(ILibrarianClient), SharedMocks.CreateLibrarianClientMock().Object }
        }).Object;

        return new ChatRequestHandler(
            llm,
            new NullLogger<ChatRequestHandler>(),
            sessionRepo,
            Mock.Of<IHubContext<ChatHub>>(),
            Mock.Of<IAttachmentStore>(),
            new SovereignWorkshop.Chat.Configuration.AttachmentsOptions { BasePath = "." },
            bgQueue,
            Mock.Of<IServiceScopeFactory>(),
            /* db */ null!,
            sp,
            Mock.Of<IContextWeaver>(),
            synthMock?.Object ?? Mock.Of<IContextSynthesizer>(),
            Mock.Of<IDiagnosticsService>(),
            Mock.Of<IAttachmentProcessor>()
        );
    }
}