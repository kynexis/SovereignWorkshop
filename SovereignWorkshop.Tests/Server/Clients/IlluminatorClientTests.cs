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
}
