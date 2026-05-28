using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Server.Controllers;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Api.Interfaces;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Controllers
{
    public class MigrationControllerTests
    {
        [Fact]
        public async Task StartBatchMigration_OuterDelegateRuns_ThenControllerEnqueuesPerCollectionJobs()
        {
            // Arrange
            var batchProcessorMock = new Mock<IBatchProcessor>(MockBehavior.Strict);
            var loggerMock = new Mock<ILogger<MigrationController>>(MockBehavior.Loose);

            var op = new OperationStatusDto
            {
                OperationId = Guid.NewGuid().ToString(),
                State = "Succeeded",
                CollectionsTouched = new List<string> { "col-a", "col-b" }
            };

            batchProcessorMock
                .Setup(b => b.StartMigrationAsync(It.IsAny<string>(), It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(op);

            var librarianClientMock = SharedMocks.CreateLibrarianClientMock(mock =>
            {
                mock.Setup(c => c.TriggerEmbedCollectionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
            });

            var spServices = new ServiceCollection();
            spServices.AddSingleton(librarianClientMock.Object);
            var scopedTestServiceProvider = spServices.BuildServiceProvider();

            Func<IServiceProvider, CancellationToken, Task>? capturedOuterScoped = null;
            var perCollectionEnqueueCalls = 0;
            var perCollectionTasks = new List<Task>();

            var bgQueueCtorMock = SharedMocks.CreateImmediateBackgroundQueueMock(
                customize: mock => mock
                    .Setup(q => q.EnqueueScopedAsync(It.IsAny<Func<IServiceProvider, CancellationToken, Task>>()))
                    .Returns<Func<IServiceProvider, CancellationToken, Task>>(f =>
                    {
                        if (capturedOuterScoped == null)
                        {
                            capturedOuterScoped = f;
                            return Task.CompletedTask;
                        }

                        perCollectionEnqueueCalls++;
                        // Start the per-collection work and capture the returned Task so we can await it later.
                        var t = Task.Run(() => f(scopedTestServiceProvider, CancellationToken.None));
                        perCollectionTasks.Add(t);
                        return Task.CompletedTask;
                    }),
                scopedServiceProvider: scopedTestServiceProvider
            );

            // Provide a mock IWeaverApiClient that will be used by the controller background job.
            var weaverClientMock = SharedMocks.CreateWeaverApiClientMock(mock =>
            {
                // Ensure the migration result contains collections so per-collection enqueue is exercised.
                mock.Setup(m =>
                        m.PostMigrationMultipartAsync(It.IsAny<string>(), It.IsAny<string>(),
                            It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new OperationStatusDto
                    {
                        State = "Succeeded",
                        PercentComplete = 100,
                        CollectionsTouched = new List<string> { "col-a", "col-b" }
                    });
            });
            var controller = new MigrationController(
                NullLoggerFactory.Instance.CreateLogger<MigrationController>(),
                bgQueueCtorMock.Object,
                SharedMocks.CreateConfiguration(new Dictionary<string, string?>
                {
                    { "Migration:TriggerRemoteEmbed", "true" }
                }),
                weaverClientMock.Object);

            var formFile = new FormFile(new MemoryStream("line1\nline2"u8.ToArray()), 0, 12, "file", "test.txt");
            var req = new MigrationController.MigrationUploadRequest
                { File = formFile, CollectionNameHint = "test-collection" };

            // Act
            var result = await controller.StartBatchMigration(req, CancellationToken.None);

            // Assert
            Assert.IsType<AcceptedAtActionResult>(result);
            Assert.NotNull(capturedOuterScoped);

            await capturedOuterScoped(scopedTestServiceProvider, CancellationToken.None);

            Assert.Equal(op.CollectionsTouched.Count, perCollectionEnqueueCalls);

            // Ensure all per-collection background work started by the queue has completed
            if (perCollectionTasks.Count > 0)
            {
                await Task.WhenAll(perCollectionTasks);
            }

            batchProcessorMock.Verify();
            bgQueueCtorMock.Verify(
                q => q.EnqueueScopedAsync(It.IsAny<Func<IServiceProvider, CancellationToken, Task>>()),
                Times.Exactly(1 + op.CollectionsTouched.Count));

            foreach (var coll in op.CollectionsTouched)
            {
                librarianClientMock.Verify(c => c.TriggerEmbedCollectionAsync(coll, It.IsAny<CancellationToken>()),
                    Times.AtLeastOnce);
            }
        }

        [Fact]
        public async Task StartBatchMigration_StreamsFile_InvokesPostMigrationMultipartAsync()
        {
            // Arrange
            var tmp = Path.GetTempFileName();
            await File.WriteAllTextAsync(tmp, "test-content");

            var fileStream = File.OpenRead(tmp);
            var formFile = new FormFile(fileStream, 0, fileStream.Length, "file", Path.GetFileName(tmp))
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/octet-stream"
            };

            var uploadReq = new MigrationController.MigrationUploadRequest
            {
                File = formFile,
                CollectionNameHint = "hint-collection"
            };

            var weaverMock = new Mock<IWeaverApiClient>(MockBehavior.Strict);
            weaverMock.Setup(w =>
                    w.PostMigrationMultipartAsync(It.IsAny<string>(), It.IsAny<string>(),
                        It.IsAny<CancellationToken>()))
                .ReturnsAsync(new OperationStatusDto { State = "Succeeded", PercentComplete = 100 });

            var bgQueueMock = new Mock<IBackgroundTaskQueue>();
            // Make the background queue execute work inline for test determinism.
            bgQueueMock.Setup(q => q.EnqueueScopedAsync(It.IsAny<Func<IServiceProvider, CancellationToken, Task>>()))
                .Returns<Func<IServiceProvider, CancellationToken, Task>>(async work =>
                {
                    await work(Mock.Of<IServiceProvider>(), CancellationToken.None);
                });

            var conf = new ConfigurationBuilder().AddInMemoryCollection().Build();
            
            var controller = new MigrationController(
                NullLoggerFactory.Instance.CreateLogger<MigrationController>(),
                bgQueueMock.Object,
                conf,
                weaverMock.Object);

            // Act
            var result = await controller.StartBatchMigration(uploadReq, CancellationToken.None);

            // Assert: Accepted result
            var accepted = Assert.IsType<Microsoft.AspNetCore.Mvc.AcceptedAtActionResult>(result);
            Assert.Equal("GetStatus", accepted.ActionName);

            // Verify the weaver multipart was called
            weaverMock.Verify(
                w => w.PostMigrationMultipartAsync(It.Is<string>(s => s.Contains("weaver_migration_")),
                    "hint-collection", It.IsAny<CancellationToken>()), Times.Once);

            // Cleanup
            fileStream.Dispose();
            File.Delete(tmp);
        }
    }
}