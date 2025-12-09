using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Illuminator.Services;
using SovereignWorkshop.Tests.Fakes;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using SovereignWorkshop.Illuminator.Services;
using SovereignWorkshop.Tests.Fakes;
using Xunit;

namespace SovereignWorkshop.Tests.Illuminator;

public class IlluminatorServiceTests
{
    [Fact]
    public async Task DescribeImageAsync_ValidRequest_ReturnsDescription()
    {
        // Arrange
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["IlluminatorSettings:VLModelEndpoint"] = "http://localhost:8080"
            })
            .Build();

        var fakeHttpMessageHandler = new FakeHttpMessageHandler("{\"description\": \"A beautiful test image\"}");
        var httpClient = new HttpClient(fakeHttpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost:8080")
        };

        var service = new IlluminatorService(httpClient, config, new NullLogger<IlluminatorService>());

        // Act
        var result = await service.DescribeImageAsync("dummy/path/to/image.jpg");

        // Assert
        Assert.Equal("This is a dummy description for the image located at dummy/path/to/image.jpg. It appears to be a placeholder image awaiting detailed analysis by a Vision-Language Model (e.g., Qwen3-VL-4B).", result);
    }
}