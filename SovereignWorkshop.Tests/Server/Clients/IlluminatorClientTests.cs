using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Core.Models.Illuminator;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshopServer.Clients;
using Xunit;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Core.Models.Illuminator;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshopServer.Clients;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Clients;

public class IlluminatorClientTests
{
    [Fact]
    public async Task UploadFileAndDescribeAsync_ValidRequest_ReturnsFileReference()
    {
        // Arrange
        var expectedFileReference = new FileReference("test.jpg", "http://localhost/uploads/test.jpg", "A test image");
        var jsonResponse = JsonSerializer.Serialize(expectedFileReference);
        
        var fakeHttpMessageHandler = new FakeHttpMessageHandler(jsonResponse);
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:5293")
        };

        var client = new IlluminatorClient(httpClient, new NullLogger<IlluminatorClient>());
        
        var fileContent = "This is a test file.";
        await using var memoryStream = new MemoryStream(Encoding.UTF8.GetBytes(fileContent));

        // Act
        var result = await client.UploadFileAndDescribeAsync(memoryStream, "test.jpg");

        // Assert
        Assert.Equal(expectedFileReference, result);
    }
}
