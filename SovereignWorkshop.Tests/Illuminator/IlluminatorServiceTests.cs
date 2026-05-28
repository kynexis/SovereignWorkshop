using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Illuminator.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Illuminator;

public class IlluminatorServiceTests
{
    [Fact]
    public async Task DescribeImageFromUrlAsync_ValidRequest_ReturnsDescription()
    {
        // Arrange
        var mockHttpClientFactory = new Mock<IHttpClientFactory>();
        var mockLlmClient = new Mock<ILLMClient>();
        var mockConfiguration = new Mock<IConfiguration>();

        // Configure IHttpClientFactory to return a real HttpClient for downloading the image
        var httpMessageHandler = new MockHttpMessageHandler("image_bytes_base64_placeholder"); // Dummy response for image download
        var httpClient = new HttpClient(httpMessageHandler);
        mockHttpClientFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(httpClient);

        // Configure ILLMClient mock to return a predefined LLMResponse
        mockLlmClient.Setup(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse { Content = "This is a detailed description of the image." });
        
        // Configure IConfiguration for the VisionModelName
        mockConfiguration.Setup(c => c["LlamaServer:Illuminator:VisionModel"]).Returns("test-vision-model");

        var service = new IlluminatorService(
            mockHttpClientFactory.Object,
            mockLlmClient.Object,
            mockConfiguration.Object,
            new NullLogger<IlluminatorService>());

        var imageUrl = "http://example.com/image.jpg";

        // Act
        var result = await service.DescribeImageFromUrlAsync(imageUrl);

        // Assert
        Assert.Equal("This is a detailed description of the image.", result);
        mockLlmClient.Verify(x => x.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}

// Helper class for mocking HttpClient responses
public class MockHttpMessageHandler : HttpMessageHandler
{
    private readonly string _responseContent;
    private readonly System.Net.HttpStatusCode _statusCode;

    public MockHttpMessageHandler(string responseContent, System.Net.HttpStatusCode statusCode = System.Net.HttpStatusCode.OK)
    {
        _responseContent = responseContent;
        _statusCode = statusCode;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = new HttpResponseMessage(_statusCode)
        {
            Content = new StringContent(_responseContent)
        };
        return Task.FromResult(response);
    }
}