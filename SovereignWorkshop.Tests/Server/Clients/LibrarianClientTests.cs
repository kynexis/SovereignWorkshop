using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Server.Clients;
using SovereignWorkshop.Tests.Fakes;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Clients;

public class LibrarianClientTests
{
    private readonly Mock<IHttpClientFactory> _mockHttpClientFactory;
    private readonly Mock<ILogger<LibrarianClient>> _mockLogger;
    private readonly LibrarianClient _librarianClient;

    public LibrarianClientTests()
    {
        _mockHttpClientFactory = new Mock<IHttpClientFactory>();
        _mockLogger = new Mock<ILogger<LibrarianClient>>();
        _librarianClient = new LibrarianClient(_mockHttpClientFactory.Object, _mockLogger.Object);
    }

    private void SetupHttpClientFactory(string clientName, string responseBody, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        var mockHttpMessageHandler = new FakeHttpMessageHandler(responseBody, statusCode);
        var httpClient = new HttpClient(mockHttpMessageHandler) { BaseAddress = new Uri("http://localhost/") };
        _mockHttpClientFactory.Setup(f => f.CreateClient(clientName)).Returns(httpClient);
    }

    [Fact]
    public void Constructor_ShouldInitializeClients()
    {
        // Assert that the constructor doesn't throw and the client is created.
        // This is implicitly tested by the test setup if no exceptions occur.
        Assert.NotNull(_librarianClient);
    }

    [Fact]
    public async Task RetrieveAsync_ShouldReturnRetrieveResponse_OnSuccess()
    {
        // Arrange
        var request = new RetrieveRequest { Query = "test query" };
        var expectedResponse = new RetrieveResponse { Contexts = new List<string> { "test context" } };
        var jsonResponse = System.Text.Json.JsonSerializer.Serialize(expectedResponse);
        SetupHttpClientFactory("Librarian.Retrieve", jsonResponse, HttpStatusCode.OK);

        // Act
        var result = await _librarianClient.RetrieveAsync(request);

        // Assert
        Assert.NotNull(result);
        Assert.IsType<RetrieveResponse>(result);
    }

    [Fact]
    public async Task RetrieveAsync_ShouldReturnNull_OnNonSuccessStatusCode()
    {
        // Arrange
        var request = new RetrieveRequest { Query = "test query" };
        SetupHttpClientFactory("Librarian.Retrieve", "{}", HttpStatusCode.BadRequest);

        // Act
        var result = await _librarianClient.RetrieveAsync(request);

        // Assert
        Assert.Null(result);
        _mockLogger.Verify(
            x => x.Log(
                It.Is<LogLevel>(l => l == LogLevel.Warning),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Librarian Retrieve returned non-success")),
                It.IsAny<Exception>(),
                It.Is<Func<It.IsAnyType, Exception, string>>((v, t) => true)),
            Times.Once);
    }
    
    [Fact]
    public async Task IntakeAsync_ShouldReturnHttpResponseMessage_OnSuccess()
    {
        // Arrange
        var request = new IntakeRequest();
        SetupHttpClientFactory("Librarian.Intake", "{}", HttpStatusCode.OK);

        // Act
        var result = await _librarianClient.IntakeAsync(request);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
    }
    
    [Fact]
    public async Task IntakeAsync_ShouldReturnHttpResponseMessage_OnNonSuccessStatusCode()
    {
        // Arrange
        var request = new IntakeRequest();
        SetupHttpClientFactory("Librarian.Intake", "{}", HttpStatusCode.InternalServerError);

        // Act
        var result = await _librarianClient.IntakeAsync(request);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
    }

    [Fact]
    public async Task HealthCheckAsync_ShouldReturnHttpResponseMessage_OnSuccess()
    {
        // Arrange
        SetupHttpClientFactory("Librarian.Retrieve", "", HttpStatusCode.OK);

        // Act
        var result = await _librarianClient.HealthCheckAsync();

        // Assert
        Assert.NotNull(result);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
    }

    [Fact]
    public async Task HealthCheckAsync_ShouldReturnHttpResponseMessage_OnFailure()
    {
        // Arrange
        SetupHttpClientFactory("Librarian.Retrieve", "", HttpStatusCode.ServiceUnavailable);

        // Act
        var result = await _librarianClient.HealthCheckAsync();

        // Assert
        Assert.NotNull(result);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
    }

    [Fact]
    public async Task ListCollectionsAsync_ShouldReturnListOfCollectionInfoDto_OnSuccess()
    {
        // Arrange
        var expectedCollections = new List<CollectionInfoDto> { new() { Name = "test-collection" } };
        var jsonResponse = System.Text.Json.JsonSerializer.Serialize(expectedCollections);
        SetupHttpClientFactory("Librarian.Retrieve", jsonResponse, HttpStatusCode.OK);

        // Act
        var result = await _librarianClient.ListCollectionsAsync();

        // Assert
        Assert.NotNull(result);
        Assert.NotEmpty(result);
        Assert.Single(result);
        Assert.Equal("test-collection", result.First().Name);
    }

    [Fact]
    public async Task ListCollectionsAsync_ShouldReturnEmptyList_OnNonSuccessStatusCode()
    {
        // Arrange
        SetupHttpClientFactory("Librarian.Retrieve", "{}", HttpStatusCode.NotFound);

        // Act
        var result = await _librarianClient.ListCollectionsAsync();

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
        _mockLogger.Verify(
            x => x.Log(
                It.Is<LogLevel>(l => l == LogLevel.Warning),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Librarian ListCollections returned non-success")),
                It.IsAny<Exception>(),
                It.Is<Func<It.IsAnyType, Exception, string>>((v, t) => true)),
            Times.Once);
    }

    [Fact]
    public async Task ListCollectionsAsync_ShouldReturnEmptyList_OnException()
    {
        // Arrange
        _mockHttpClientFactory.Setup(f => f.CreateClient("Librarian.Retrieve"))
            .Returns(new HttpClient(new MockHttpMessageHandlerWithError()) { BaseAddress = new Uri("http://localhost/") });

        // Act
        var result = await _librarianClient.ListCollectionsAsync();

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
        _mockLogger.Verify(
            x => x.Log(
                It.Is<LogLevel>(l => l == LogLevel.Warning),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Librarian ListCollections failed.")),
                It.IsAny<Exception>(),
                It.Is<Func<It.IsAnyType, Exception, string>>((v, t) => true)),
            Times.Once);
    }

    [Fact]
    public async Task TriggerEmbedCollectionAsync_ShouldReturnHttpResponseMessage_OnSuccess()
    {
        // Arrange
        var collectionName = "test-collection";
        SetupHttpClientFactory("Librarian.Intake", "", HttpStatusCode.Accepted);

        // Act
        var result = await _librarianClient.TriggerEmbedCollectionAsync(collectionName);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
    }

    [Fact]
    public async Task TriggerEmbedCollectionAsync_ShouldThrowArgumentException_OnNullOrWhiteSpaceCollectionName()
    {
        // Arrange
        string collectionName = null!;

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() => _librarianClient.TriggerEmbedCollectionAsync(collectionName));
    }

    [Fact]
    public async Task TriggerEmbedCollectionAsync_ShouldReturnHttpResponseMessage_OnNonSuccessStatusCode()
    {
        // Arrange
        var collectionName = "test-collection";
        SetupHttpClientFactory("Librarian.Intake", "", HttpStatusCode.InternalServerError);

        // Act
        var result = await _librarianClient.TriggerEmbedCollectionAsync(collectionName);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
        _mockLogger.Verify(
            x => x.Log(
                It.Is<LogLevel>(l => l == LogLevel.Warning),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("TriggerEmbedCollectionAsync: remote embed returned")),
                It.IsAny<Exception>(),
                It.Is<Func<It.IsAnyType, Exception, string>>((v, t) => true)),
            Times.Once);
    }
    
    [Fact]
    public async Task TriggerEmbedCollectionAsync_ShouldThrowException_OnHttpRequestException()
    {
        // Arrange
        var collectionName = "test-collection";
        _mockHttpClientFactory.Setup(f => f.CreateClient("Librarian.Intake"))
            .Returns(new HttpClient(new MockHttpMessageHandlerWithError()) { BaseAddress = new Uri("http://localhost/") });

        // Act & Assert
        await Assert.ThrowsAsync<HttpRequestException>(() => _librarianClient.TriggerEmbedCollectionAsync(collectionName));
        _mockLogger.Verify(
            x => x.Log(
                It.Is<LogLevel>(l => l == LogLevel.Error),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("TriggerEmbedCollectionAsync failed for")),
                It.IsAny<Exception>(),
                It.Is<Func<It.IsAnyType, Exception, string>>((v, t) => true)),
            Times.Once);
    }

    // Helper class for simulating HTTP client throwing an exception
    private class MockHttpMessageHandlerWithError : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            throw new HttpRequestException("Simulated HTTP request exception.");
        }
    }
}
