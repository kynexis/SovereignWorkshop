using System;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Server.Clients;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Clients;

public class IlluminatorClientTests
{
    [Fact]
    public async Task DescribeUrlAsync_ValidRequest_ReturnsDescription()
    {
        // Arrange
        var expectedDescription = "A test description.";
        var jsonResponse = $"{{\"description\": \"{expectedDescription}\"}}";
        
        var fakeHttpMessageHandler = new FakeHttpMessageHandler(jsonResponse);
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293") // Base address of the Illuminator service
        };

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());
        
        var imageUrl = "http://localhost:5293/uploads/image.jpg"; // URL that Illuminator will process

        // Act
        var result = await client.DescribeUrlAsync(imageUrl);

        // Assert
        Assert.Equal(expectedDescription, result);
    }
    
    [Fact]
    public async Task DescribeUrlAsync_IlluminatorServiceReturnsNull_ReturnsNull()
    {
        // Arrange
        var fakeHttpMessageHandler = new FakeHttpMessageHandler("{}", System.Net.HttpStatusCode.OK); // Empty response
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293")
        };

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());
        var imageUrl = "http://localhost:5293/uploads/image.jpg";

        // Act
        var result = await client.DescribeUrlAsync(imageUrl);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task DescribeUrlAsync_IlluminatorServiceReturnsError_ReturnsNull()
    {
        // Arrange
        var fakeHttpMessageHandler = new FakeHttpMessageHandler("Internal server error", System.Net.HttpStatusCode.InternalServerError); // Error response
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293")
        };

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());
        var imageUrl = "http://localhost:5293/uploads/image.jpg";

        // Act
        var result = await client.DescribeUrlAsync(imageUrl);

        // Assert
        Assert.Null(result);
    }
 [Fact]
    public async Task UploadAttachmentAsync_Success_ReturnsFileUrl()
    {
        // Arrange
        var jsonResponse = "{\"fileUrl\":\"http://localhost:5293/uploads/abc.jpg\"}";
        var fakeHttpMessageHandler = new FakeHttpMessageHandler(jsonResponse, System.Net.HttpStatusCode.OK);
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293")
        };

        // Create a small temp file to act as the local file
        var tempFile = System.IO.Path.GetTempFileName();
        await System.IO.File.WriteAllTextAsync(tempFile, "dummy");

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());

        // Act
        var result = await client.UploadAttachmentAsync(tempFile);

        // Cleanup temp file
        System.IO.File.Delete(tempFile);

        // Assert
        Assert.Equal("http://localhost:5293/uploads/abc.jpg", result);
    }

    [Fact]
    public async Task UploadAttachmentAsync_FileMissing_ReturnsNull()
    {
        // Arrange
        var fakeHttpMessageHandler = new FakeHttpMessageHandler("{}", System.Net.HttpStatusCode.OK);
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293")
        };

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());

        // Act
        var result = await client.UploadAttachmentAsync("/path/does/not/exist.file");

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task UploadAttachmentAsync_IlluminatorReturnsNoFileUrl_ReturnsNull()
    {
        // Arrange
        var fakeHttpMessageHandler = new FakeHttpMessageHandler("{}", System.Net.HttpStatusCode.OK);
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293")
        };

        var tempFile = System.IO.Path.GetTempFileName();
        await System.IO.File.WriteAllTextAsync(tempFile, "dummy");

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());

        // Act
        var result = await client.UploadAttachmentAsync(tempFile);

        // Cleanup
        System.IO.File.Delete(tempFile);

        // Assert
        Assert.Null(result);
    }

    // NEW tests for GetLocalFileUriAsync
    [Fact]
    public async Task GetLocalFileUriAsync_FileExists_ReturnsFileUri()
    {
        // Arrange
        var fakeHttpMessageHandler = new FakeHttpMessageHandler("{\"description\":\"ok\"}", System.Net.HttpStatusCode.OK);
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293")
        };

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());

        var tempFile = System.IO.Path.GetTempFileName();
        await System.IO.File.WriteAllTextAsync(tempFile, "dummy");

        // Act
        var result = await client.GetLocalFileUriAsync(tempFile);

        // Cleanup
        System.IO.File.Delete(tempFile);

        // Assert: implementation returns file:// URI for an absolute path
        Assert.NotNull(result);
        Assert.StartsWith("file://", result);
    }

    [Fact]
    public async Task GetLocalFileUriAsync_FileMissing_ReturnsNull()
    {
        // Arrange
        var fakeHttpMessageHandler = new FakeHttpMessageHandler("{}", System.Net.HttpStatusCode.OK);
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293")
        };

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());

        // Act
        var result = await client.GetLocalFileUriAsync("/path/does/not/exist.file");

        // Assert
        Assert.Null(result);
    }
}

