using System;
using System.IO;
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
        public async Task StartBatchMigration_EnqueuesOuterBackgroundJob_WhenFileUploaded()
        {
            // Arrange
            var batchProcessorMock = new Mock<IBatchProcessor>(MockBehavior.Loose);
            var loggerMock = new Mock<ILogger<MigrationController>>(MockBehavior.Loose);

            // Mock the constructor-injected background queue (not used by outer enqueue path but required by ctor)
            var bgQueueCtorMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Loose);
            bgQueueCtorMock
                .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
                .Returns(Task.CompletedTask);

            var librarianServiceMock = new Mock<ILibrarianService>(MockBehavior.Loose);

            var controller = new MigrationController(batchProcessorMock.Object, loggerMock.Object,
                bgQueueCtorMock.Object, librarianServiceMock.Object);

            // Prepare a mock IBackgroundTaskQueue that will be returned from HttpContext.RequestServices
            var bgQueueRequestMock = new Mock<IBackgroundTaskQueue>(MockBehavior.Strict);
            bool enqueueCalled = false;
            bgQueueRequestMock
                .Setup(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()))
                .Callback<Func<CancellationToken, Task>>(d =>
                {
                    enqueueCalled = true;
                })
                .Returns(Task.CompletedTask);

            // Build a ServiceProvider that returns our request-scoped queue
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
            var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(fileContent));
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

            // Act
            var result = await controller.StartBatchMigration(req);

            // Assert
            Assert.IsType<AcceptedAtActionResult>(result);
            Assert.True(enqueueCalled, "Expected outer background queue EnqueueAsync to be invoked.");
            bgQueueRequestMock.Verify(q => q.EnqueueAsync(It.IsAny<Func<CancellationToken, Task>>()), Times.Once);
        }
    }
}