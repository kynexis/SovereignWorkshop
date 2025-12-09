using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshopServer.Controllers;
using Xunit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Tests.Helpers;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshopServer.Controllers;
using Xunit;

namespace SovereignWorkshop.Tests.Server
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

            var controller = new MigrationController(batchProcessorMock.Object, loggerMock.Object,
                bgQueueCtorMock.Object, librarianClientMock.Object);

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
    }
}