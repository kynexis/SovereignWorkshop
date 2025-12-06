using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Models.Weaver;
using SovereignWorkshop.Weaver.Interfaces;
using SovereignWorkshopServer.Controllers;
using SovereignWorkshop.Librarian.Services;
using Xunit;
using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Tests
{
    public class MigrationControllerTests
    {
        [Fact]
        public async Task StartBatchMigration_OuterDelegateRuns_ThenControllerEnqueuesPerCollectionJobs()
        {
            // Arrange
            var batchProcessorMock = new Mock<IBatchProcessor>(MockBehavior.Strict);
            var loggerMock = new Mock<ILogger<MigrationController>>(MockBehavior.Loose);

            // Prepare a fake operation status that indicates success and touched two collections
            var op = new OperationStatusDto
            {
                OperationId = Guid.NewGuid().ToString(),
                State = "Succeeded",
                PercentComplete = 100,
                Message = "Done",
                CollectionsTouched = new System.Collections.Generic.List<string> { "col-a", "col-b" },
                CreatedChunksCount = 2
            };

            // BatchProcessor will be called by the outer delegate; return our op
            batchProcessorMock
                .Setup(b => b.StartMigrationAsync(It.IsAny<string>(), It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(op);

            // This mock will be injected into MigrationController constructor and should receive both the outer enqueue (the migration processor)
            // and later per-collection enqueues. We must mock EnqueueScopedAsync (controller now uses scope-aware queue).
            var bgQueueCtorMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Strict);
            int perCollectionEnqueueCalls = 0;
            Func<IServiceProvider, CancellationToken, Task>? capturedOuterScoped = null;

            // librarianClientMock is needed by the scoped service provider below; declare and set up it first.
            var librarianClientMock = new Mock<SovereignWorkshop.Core.Clients.ILibrarianClient>(MockBehavior.Loose);
            librarianClientMock.Setup(c =>
                    c.TriggerEmbedCollectionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.OK));

            // Prepare a small service provider that will be supplied when executing scoped delegates.
            var spServices = new ServiceCollection();
            spServices.AddSingleton<SovereignWorkshop.Core.Clients.ILibrarianClient>(librarianClientMock.Object);
            var scopedTestServiceProvider = spServices.BuildServiceProvider();

            bgQueueCtorMock
                .Setup(q => q.EnqueueScopedAsync(It.IsAny<Func<IServiceProvider, CancellationToken, Task>>()))
                .Returns<Func<IServiceProvider, CancellationToken, Task>>(f =>
                {
                    if (capturedOuterScoped == null)
                    {
                        // first call is the outer (migration) delegate
                        capturedOuterScoped = f;
                    }
                    else
                    {
                        // subsequent calls are per-collection enqueues; run them to simulate worker execution.
                        perCollectionEnqueueCalls++;
                        _ = Task.Run(() => f(scopedTestServiceProvider, CancellationToken.None));
                    }

                    return Task.CompletedTask;
                });
            
            // Also allow tests that still call EnqueueAsync (some code paths) — treat similarly: capture and run.
            bgQueueCtorMock
                .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
                .Returns<Func<CancellationToken, Task>>(d =>
                {
                    // For safety, run any simple delegates if the controller still uses EnqueueAsync
                    _ = Task.Run(() => d(CancellationToken.None));
                    return Task.CompletedTask;
                });
            
            // When TriggerEmbedCollectionAsync is called, return 200 OK
            librarianClientMock.Setup(c =>
                    c.TriggerEmbedCollectionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.OK));

            var controller = new MigrationController(batchProcessorMock.Object, loggerMock.Object,
                bgQueueCtorMock.Object, librarianClientMock.Object);

            // Create a small in-memory file to simulate upload
            var fileContent = "line1\nline2";
            var bytes = System.Text.Encoding.UTF8.GetBytes(fileContent);
            var stream = new MemoryStream(bytes);
            var formFile = new FormFile(stream, 0, stream.Length, "file", "test.txt")
            {
                Headers = new HeaderDictionary(),
                ContentType = "text/plain"
            };

            var req = new MigrationController.MigrationUploadRequest
            {
                File = formFile,
                CollectionNameHint = "test-collection"
            };

            // Act: call controller to schedule the outer task
            var result = await controller.StartBatchMigration(req, CancellationToken.None);

            // Assert: controller returned AcceptedAtActionResult and outer enqueue delegate was captured
            Assert.IsType<AcceptedAtActionResult>(result);
            Assert.NotNull(capturedOuterScoped);

            // Execute the captured scoped outer delegate using our test ServiceProvider so inner per-collection enqueues can resolve ILibrarianClient.
            await capturedOuterScoped!(scopedTestServiceProvider, CancellationToken.None);

            // Verify that the constructor-injected queue was used to enqueue one per touched collection
            Assert.Equal(op.CollectionsTouched.Count, perCollectionEnqueueCalls);

            // Verify mocks
            batchProcessorMock.Verify(
                b => b.StartMigrationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
                Times.Once);
            // The constructor-injected queue should have been used: one outer enqueue + one per collection delegates.
            bgQueueCtorMock.Verify(
                q => q.EnqueueScopedAsync(It.IsAny<Func<IServiceProvider, CancellationToken, Task>>()),
                Times.Exactly(1 + op.CollectionsTouched.Count));

            // Also verify that MigrationController used the ILibrarianClient to request the remote embed for each collection.
            foreach (var coll in op.CollectionsTouched)
            {
                librarianClientMock.Verify(c => c.TriggerEmbedCollectionAsync(coll, It.IsAny<CancellationToken>()),
                    Times.AtLeastOnce);
            }
        }
    }
}