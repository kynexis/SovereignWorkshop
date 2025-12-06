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
                .Setup(b => b.StartMigrationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(op);

            // This mock will be injected into MigrationController constructor and should receive per-collection enqueues.
            var bgQueueCtorMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Strict);
            int perCollectionEnqueueCalls = 0;
            bgQueueCtorMock
                .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
                .Returns<Func<CancellationToken, Task>>(d =>
                {
                    // record that controller attempted to enqueue a per-collection background job
                    perCollectionEnqueueCalls++;
                    return Task.CompletedTask;
                });

            var librarianClientMock = new Mock<SovereignWorkshop.Core.Clients.ILibrarianClient>(MockBehavior.Loose);
            // When TriggerEmbedCollectionAsync is called, return 200 OK
            librarianClientMock.Setup(c =>
                    c.TriggerEmbedCollectionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.OK));

            var controller = new MigrationController(batchProcessorMock.Object, loggerMock.Object,
                bgQueueCtorMock.Object, librarianClientMock.Object);

            // Prepare a mock IBackgroundTaskQueue that will be returned from HttpContext.RequestServices
            // This is the outer queue used by the controller to schedule the long-running migration task.
            var bgQueueRequestMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Strict);
            Func<CancellationToken, Task>? capturedOuterDelegate = null;
            bgQueueRequestMock
                .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
                .Returns<Func<CancellationToken, Task>>(d =>
                {
                    // capture the delegate so we can invoke it to simulate background work running
                    capturedOuterDelegate = d;
                    return Task.CompletedTask;
                });

            // Build a ServiceProvider that returns our request-scoped outer queue
            var services = new ServiceCollection();
            services.AddSingleton<IBackgroundTaskQueue>(bgQueueRequestMock.Object);
            var sp = services.BuildServiceProvider();

            // Attach HttpContext with RequestServices to controller
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = sp }
            };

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
            var result = await controller.StartBatchMigration(req);

            // Assert: controller returned AcceptedAtActionResult and outer enqueue was captured
            Assert.IsType<AcceptedAtActionResult>(result);
            Assert.NotNull(capturedOuterDelegate);

            // Now simulate the background worker executing the captured delegate.
            // The delegate will read the temporary file and call batchProcessor.StartMigrationAsync (which we mocked).
            await capturedOuterDelegate!(CancellationToken.None);

            // Verify that the constructor-injected queue was used to enqueue one per touched collection
            Assert.Equal(op.CollectionsTouched.Count, perCollectionEnqueueCalls);

            // Verify mocks
            batchProcessorMock.Verify(
                b => b.StartMigrationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
                Times.Once);
            // Controller's RequestServices queue is invoked for the outer task and (in this implementation) again when scheduling the single collection hint job,
            // so expect exactly 2 calls here.
            bgQueueRequestMock.Verify(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()),
                Times.Exactly(2)); // outer enqueue + fallback enqueue
            bgQueueCtorMock.Verify(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()),
                Times.Exactly(op.CollectionsTouched.Count)); // per-collection enqueues

            // Also verify that MigrationController used the ILibrarianClient to request the remote embed for each collection.
            foreach (var coll in op.CollectionsTouched)
            {
                librarianClientMock.Verify(c => c.TriggerEmbedCollectionAsync(coll, It.IsAny<CancellationToken>()),
                    Times.AtLeastOnce);
            }
        }
    }
}