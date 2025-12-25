using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Illuminator.Services;
using SovereignWorkshop.Server.Models;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Weaver.Api.Interfaces;

// Small central place for often-used mocks and test doubles.
namespace SovereignWorkshop.Tests.Helpers;

public static class SharedMocks
{
    
    public static Mock<IWeaverApiClient> CreateWeaverApiClientMock(Action<Mock<IWeaverApiClient>>? customize = null)
    {
        var mock = new Mock<IWeaverApiClient>(MockBehavior.Loose);
        mock.Setup(m => m.SynthesizeContextAsync(It.IsAny<SynthRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SynthResponse { SynthesizedContext = "[synth]" });
        mock.Setup(m => m.PostVolumeAsync(It.IsAny<ArchiveVolumeDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        mock.Setup(m => m.StartMigrationFromContentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OperationStatusDto { State = "Succeeded", PercentComplete = 100 });
        mock.Setup(m => m.PostMigrationMultipartAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OperationStatusDto { State = "Succeeded", PercentComplete = 100 });

        customize?.Invoke(mock);
        return mock;
    }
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
                // Immediately execute the work and return the task, making it synchronous in the test context.
                return work(scopedServiceProvider ?? new Mock<IServiceProvider>().Object, CancellationToken.None);
            });

        bgMock
            .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
            .Returns<Func<CancellationToken, Task>>(work =>
            {
                // Immediately execute the work and return the task.
                return work(CancellationToken.None);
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
        mock.Setup(m => m.RetrieveAsync(It.IsAny<RetrieveRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RetrieveResponse
            {
                CollectionName = "test-collection",
                Contexts = new List<string> { "context1" }
            });

        mock.Setup(m => m.HealthCheckAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        
        mock.Setup(m => m.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.Accepted));

        customize?.Invoke(mock);
        return mock;
    }

    public static Mock<IIlluminatorClient> CreateIlluminatorClientMock(
        Action<Mock<IIlluminatorClient>>? customize = null)
    {
        var mock = new Mock<IIlluminatorClient>(MockBehavior.Loose);
        mock.Setup(c => c.DescribeUrlAsync(It.IsAny<string>()))
            .ReturnsAsync("A test description from Illuminator.");
        // Default UploadAttachmentAsync returns a hosted URL to simulate successful upload.
        mock.Setup(c => c.UploadAttachmentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string localPath, CancellationToken ct) =>
            {
                // emulate mapping local path -> hosted url
                var fileName = System.IO.Path.GetFileName(localPath);
                return Task.FromResult<string?>($"http://localhost:5293/uploads/{Uri.EscapeDataString(fileName)}");
            });
        customize?.Invoke(mock);
        return mock;
    }
    
    public static Mock<IIlluminatorService> CreateIlluminatorServiceMock(Action<Mock<IIlluminatorService>>? customize = null)
    {
        var mock = new Mock<IIlluminatorService>(MockBehavior.Loose);
        mock.Setup(s => s.DescribeImageFromUrlAsync(It.IsAny<string>()))
            .ReturnsAsync("A test description from IlluminatorService.");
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
        mock.Setup(c => c.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse { Content = "assistant reply" });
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
                It.IsAny<IEnumerable<string>>(),
                It.IsAny<string>(),
                It.IsAny<IReadOnlyList<ServerMessage>>(),
                It.IsAny<Guid>(), // New parameter
                It.IsAny<List<string>>(), // New parameter
                It.IsAny<ModelSettings?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(synthesizedContext);
        return mock;
    }
}