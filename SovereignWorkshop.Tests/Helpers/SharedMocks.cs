using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshopServer.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using SovereignWorkshop.Weaver.Interfaces;

namespace SovereignWorkshop.Tests.Helpers;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshopServer.Repositories;

// Small central place for often-used mocks and test doubles.
public static class SharedMocks
{
    public static Mock<ISessionRepository> CreateSessionRepositoryMock(Action<Mock<ISessionRepository>>? customize = null)
    {
        var mock = new Mock<ISessionRepository>(MockBehavior.Strict);

        // reasonable defaults that many tests rely on
        mock.Setup(r => r.GetByIdAsync(It.IsAny<Guid>())).ReturnsAsync((SessionEntityDto?)null);
        mock.Setup(r => r.CreateAsync(It.IsAny<SessionInternalDto>()))
            .ReturnsAsync((SessionInternalDto dto) => new SessionEntityDto(dto.Id, dto.Name, dto.CreatedUtc, dto.UpdatedUtc, dto));
        mock.Setup(r => r.AppendMessageAsync(It.IsAny<Guid>(), It.IsAny<ServerMessage>()))
            .Returns<Guid, ServerMessage>((g, m) => Task.FromResult(true));

        customize?.Invoke(mock);
        return mock;
    }

    public static Mock<IBackgroundTaskQueue> CreateImmediateBackgroundQueueMock(
        Action<Mock<IBackgroundTaskQueue>>? customize = null, 
        IServiceProvider? scopedServiceProvider = null)
    {
        var bgMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Loose);

        bgMock
            .Setup(q => q.EnqueueScopedAsync(It.IsAny<Func<IServiceProvider, CancellationToken, Task>>()))
            .Returns<Func<IServiceProvider, CancellationToken, Task>>(work =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        // Use the provided provider, or a default empty one.
                        await work(scopedServiceProvider ?? new Mock<IServiceProvider>().Object, CancellationToken.None);
                    }
                    catch
                    {
                        // ignored for tests
                    }
                });
                return Task.CompletedTask;
            });

        bgMock
            .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
            .Returns<Func<CancellationToken, Task>>(work =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await work(CancellationToken.None);
                    }
                    catch { }
                });
                return Task.CompletedTask;
            });

        bgMock.Setup(q => q.ReportError(It.IsAny<Exception>())).Verifiable();
        bgMock.Setup(q => q.GetQueuedCount()).Returns(0);
        bgMock.Setup(q => q.GetRecentErrors()).Returns(Array.Empty<string>());
        bgMock.Setup(q => q.ClearRecentErrors()).Verifiable();
        bgMock.Setup(q => q.WaitForEmptyAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        bgMock.Setup(q => q.DequeueAsync(It.IsAny<CancellationToken>())).ReturnsAsync((Func<CancellationToken, Task>?)null);

        customize?.Invoke(bgMock);
        return bgMock;
    }

    public static Mock<ILibrarianClient> CreateLibrarianClientMock(Action<Mock<ILibrarianClient>>? customize = null)
    {
        var mock = new Mock<ILibrarianClient>(MockBehavior.Loose);

        // default: return a simple non-null RetrieveResponse (many tests expect synth path)
        mock.Setup(m => m.RetrieveAsync(It.IsAny<Core.Models.Librarian.RetrieveRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Core.Models.Librarian.RetrieveResponse
            {
                CollectionName = "test-collection",
                Contexts = new List<string> { "context1" }
            });

        mock.Setup(m => m.HealthCheckAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK));
        
        mock.Setup(m => m.IntakeAsync(It.IsAny<Core.Models.Librarian.IntakeRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Accepted));

        customize?.Invoke(mock);
        return mock;
    }

    // builds IServiceProvider mock that resolves the provided service mapping
    public static Mock<IServiceProvider> CreateServiceProviderMock(IDictionary<Type, object>? services = null)
    {
        var spMock = new Mock<IServiceProvider>(MockBehavior.Loose);
        services ??= new Dictionary<Type, object>();
        spMock.Setup(sp => sp.GetService(It.IsAny<Type>()))
            .Returns((Type t) => services.TryGetValue(t, out var obj) ? obj : null);
        return spMock;
    }
    
    public static Mock<ILLMClient> CreateLlmClientMock(Action<Mock<ILLMClient>>? customize = null)
    {
        var mock = new Mock<ILLMClient>(MockBehavior.Loose);
        mock.Setup(c => c.GetResponseAsync(It.IsAny<Core.Models.LLM.LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Core.Models.LLM.LLMResponse { Content = "assistant reply" });
        customize?.Invoke(mock);
        return mock;
    }

    public static Mock<IHttpClientFactory> CreateHttpClientFactoryMock(string responseBody = "{}", System.Net.HttpStatusCode code = System.Net.HttpStatusCode.OK)
    {
        var factoryMock = new Mock<IHttpClientFactory>(MockBehavior.Loose);
        var handler = new FakeHttpMessageHandler(responseBody, code);
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(client);
        return factoryMock;
    }

    public static IConfiguration CreateConfiguration(Dictionary<string, string?>? settings = null)
    {
        settings ??= new Dictionary<string, string?>();
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }
    
    public static Mock<IHostEnvironment> CreateHostEnvironmentMock(string contentRoot = "")
    {
        var mock = new Mock<IHostEnvironment>();
        mock.Setup(e => e.ContentRootPath).Returns(string.IsNullOrEmpty(contentRoot) ? Directory.GetCurrentDirectory() : contentRoot);
        return mock;
    }
    
    public static Mock<IContextSynthesizer> CreateSynthesizerMock(string synthesizedContext = "[Synthesized Context]")
    {
        var mock = new Mock<IContextSynthesizer>(MockBehavior.Loose);
        mock.Setup(s => s.ProcessAndInjectContextAsync(
                It.IsAny<List<string>>(),
                It.IsAny<string>(),
                It.IsAny<IReadOnlyList<ServerMessage>>(),
                It.IsAny<Core.Models.LLM.ModelSettings?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(synthesizedContext);
        return mock;
    }
}
