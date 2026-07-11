using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services.Terminal.Commands;
using SovereignWorkshop.Tests.Fakes;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class CacheCommandHandlerTests
{
    readonly ListLogger<CacheCommandHandler> _logger;

    public CacheCommandHandlerTests()
    {
        _logger = new ListLogger<CacheCommandHandler>();
    }

    [Fact]
    public async Task ExecuteAsync_ColonMetrics_ParsesCorrectly()
    {
        var body = @"# HELP llamacpp:tokens_predicted_total Total generated tokens.
# TYPE llamacpp:tokens_predicted_total counter
llamacpp:tokens_predicted_total 12340
# HELP llamacpp:tokens_evaluated_total Total prompt tokens.
# TYPE llamacpp:tokens_evaluated_total counter
llamacpp:tokens_evaluated_total 45600
# HELP llamacpp:predicted_tokens_seconds Tokens per second.
# TYPE llamacpp:predicted_tokens_seconds gauge
llamacpp:predicted_tokens_seconds 42.5
# HELP llamacpp:kv_cache_usage_ratio KV cache usage ratio.
# TYPE llamacpp:kv_cache_usage_ratio gauge
llamacpp:kv_cache_usage_ratio 0.673
# HELP llamacpp:kv_cache_tokens_total KV cache tokens.
# TYPE llamacpp:kv_cache_tokens_total gauge
llamacpp:kv_cache_tokens_total 67300
";

        var handler = CreateHandler(body);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("12340", result.Output);
        Assert.Contains("45600", result.Output);
        Assert.Contains("42.5 tok/s", result.Output);
        Assert.Contains("67.3%", result.Output);
        Assert.Contains("67300", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_UnderscoreMetrics_ParsesCorrectly()
    {
        var body = @"llamacpp_tokens_predicted_total 5000
llamacpp_tokens_evaluated_total 10000
llamacpp_predicted_tokens_seconds 30.0
llamacpp_kv_cache_usage_ratio 0.5
llamacpp_kv_cache_tokens_total 5000
";

        var handler = CreateHandler(body);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("5000", result.Output);
        Assert.Contains("10000", result.Output);
        Assert.Contains("30.0 tok/s", result.Output);
        Assert.Contains("50.0%", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_MissingMetrics_ShowsNA()
    {
        var body = @"# Empty metrics
";

        var handler = CreateHandler(body);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("N/A", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_LabelsInMetric_ParsesCorrectly()
    {
        var body = "llamacpp:tokens_predicted_total{slot=\"0\"} 9999\n"
                 + "llamacpp:tokens_evaluated_total{slot=\"0\"} 8888\n"
                 + "llamacpp:predicted_tokens_seconds 25.3\n"
                 + "llamacpp:kv_cache_usage_ratio 0.88\n"
                 + "llamacpp:kv_cache_tokens_total 8800\n";

        var handler = CreateHandler(body);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("9999", result.Output);
        Assert.Contains("8888", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_HttpError_ReturnsFailure()
    {
        var fakeHandler = new FakeHttpMessageHandler("error", HttpStatusCode.ServiceUnavailable);
        var client = new HttpClient(fakeHandler) { BaseAddress = new Uri("http://localhost:8080/") };

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient("LlamaServer.Local")).Returns(client);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "LlamaServer:Local:Endpoint", "http://localhost:8080" }
            })
            .Build();

        var handler = new CacheCommandHandler(factoryMock.Object, config, _logger);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result!.Success);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task ExecuteAsync_NoClient_ReturnsFailure()
    {
        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient("LlamaServer.Local")).Returns((HttpClient)null!);

        var config = new ConfigurationBuilder().Build();

        var handler = new CacheCommandHandler(factoryMock.Object, config, _logger);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result!.Success);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void Name_IsSlashCache()
    {
        var handler = CreateHandler("");
        Assert.Equal("/cache", handler.Name);
    }

    CacheCommandHandler CreateHandler(string responseBody)
    {
        var fakeHandler = new FakeHttpMessageHandler(responseBody);
        var client = new HttpClient(fakeHandler) { BaseAddress = new Uri("http://localhost:8080/") };

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient("LlamaServer.Local")).Returns(client);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "LlamaServer:Local:Endpoint", "http://localhost:8080" }
            })
            .Build();

        return new CacheCommandHandler(factoryMock.Object, config, _logger);
    }
}
