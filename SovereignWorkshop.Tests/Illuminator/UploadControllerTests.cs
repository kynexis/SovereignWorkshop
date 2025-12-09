using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Models.Illuminator;
using SovereignWorkshop.Illuminator.Controllers;
using SovereignWorkshop.Illuminator.Services;
using Xunit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Models.Illuminator;
using SovereignWorkshop.Illuminator.Controllers;
using SovereignWorkshop.Illuminator.Services;
using Xunit;
using Microsoft.AspNetCore.Hosting;

namespace SovereignWorkshop.Tests.Illuminator;

public class UploadControllerTests
{
    [Fact]
    public async Task UploadFile_NoFile_ReturnsBadRequest()
    {
        // Arrange
        var envMock = new Mock<IWebHostEnvironment>();
        var illuminatorServiceMock = new Mock<IIlluminatorService>();
        var controller = new UploadController(envMock.Object, new NullLogger<UploadController>(), illuminatorServiceMock.Object);

        // Act
        var result = await controller.UploadFile(null);

        // Assert
        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task UploadFile_ValidFile_ReturnsOkWithFileReference()
    {
        // Arrange
        var webRootPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(Path.Combine(webRootPath, "uploads"));

        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(m => m.WebRootPath).Returns(webRootPath);

        var illuminatorServiceMock = new Mock<IIlluminatorService>();
        illuminatorServiceMock.Setup(s => s.DescribeImageAsync(It.IsAny<string>()))
            .ReturnsAsync("A beautiful test image");

        var controller = new UploadController(envMock.Object, new NullLogger<UploadController>(), illuminatorServiceMock.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    Request =
                    {
                        Scheme = "http",
                        Host = new HostString("localhost")
                    }
                }
            }
        };

        var fileMock = new Mock<IFormFile>();
        fileMock.Setup(f => f.FileName).Returns("test.jpg");
        fileMock.Setup(f => f.Length).Returns(1024);
        fileMock.Setup(f => f.CopyToAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await controller.UploadFile(fileMock.Object);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var fileReference = Assert.IsType<FileReference>(okResult.Value);

        Assert.Equal("A beautiful test image", fileReference.Description);
        Assert.EndsWith("_test.jpg", fileReference.FileName);
        Assert.StartsWith("http://localhost/uploads/", fileReference.FileUrl);

        illuminatorServiceMock.Verify(s => s.DescribeImageAsync(It.IsAny<string>()), Times.Once);

        // Cleanup
        Directory.Delete(webRootPath, true);
    }
}
