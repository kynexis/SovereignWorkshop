using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.Agentic;
using SovereignWorkshop.Server.Services.MCP;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class AgenticExecutorTests
{
    readonly Mock<ILLMClient> _mockLlm;
    readonly Mock<IMcpService> _mockMcp;
    readonly Mock<IToolRegistryService> _mockRegistry;
    readonly Mock<ILogger<AgenticExecutor>> _mockLogger;

    public AgenticExecutorTests()
    {
        _mockLlm = new Mock<ILLMClient>();
        _mockMcp = new Mock<IMcpService>();
        _mockRegistry = new Mock<IToolRegistryService>();
        _mockLogger = new Mock<ILogger<AgenticExecutor>>();
    }

    AgenticExecutor CreateExecutor()
    {
        return new AgenticExecutor(
            _mockLlm.Object,
            _mockMcp.Object,
            _mockRegistry.Object,
            _mockLogger.Object);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsContent_WhenNoToolCalls()
    {
        _mockRegistry.Setup(r => r.GetToolDefinitionsForLlamaServer(It.IsAny<string[]>()))
            .Returns("[]");

        _mockLlm.Setup(l => l.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse
            {
                Content = "The answer is 42."
            });

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("What is the meaning of life?", null, 1);

        Assert.Equal("The answer is 42.", result.Content);
        Assert.Equal(1, result.Iterations);
        Assert.Empty(result.ToolResults);
        Assert.False(result.HitMaxIterations);
    }

    [Fact]
    public async Task ExecuteAsync_ExecutesToolCalls_ThenContinues()
    {
        _mockRegistry.Setup(r => r.GetToolDefinitionsForLlamaServer(It.IsAny<string[]>()))
            .Returns("[{\"type\":\"function\",\"function\":{\"name\":\"grep_file\",\"description\":\"Search files\",\"parameters\":{\"type\":\"object\",\"properties\":{},\"required\":[]}}}]]");

        _mockLlm.SetupSequence(l => l.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse
            {
                Content = "",
                ToolCalls = new List<ToolCall>
                {
                    new ToolCall("call_abc", "grep_file", "{\"pattern\":\"foo\"}")
                }
            })
            .ReturnsAsync(new LLMResponse
            {
                Content = "Found the pattern in file.txt."
            });

        _mockMcp.Setup(m => m.ExecuteToolAsync("grep_file", "{\"pattern\":\"foo\"}", It.IsAny<CancellationToken>()))
            .ReturnsAsync("file.txt:12: foo bar baz");

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("Search for 'foo'", null, 1);

        Assert.Equal("Found the pattern in file.txt.", result.Content);
        Assert.Equal(2, result.Iterations);
        Assert.Single(result.ToolResults);
        Assert.Equal("grep_file", result.ToolResults[0].ToolName);
        Assert.Equal("call_abc", result.ToolResults[0].ToolCallId);
        Assert.False(result.HitMaxIterations);
    }

    [Fact]
    public async Task ExecuteAsync_HitsMaxIterations_ReturnsWithFlag()
    {
        _mockRegistry.Setup(r => r.GetToolDefinitionsForLlamaServer(It.IsAny<string[]>()))
            .Returns("[{\"type\":\"function\",\"function\":{\"name\":\"loop_tool\",\"description\":\"loops\",\"parameters\":{\"type\":\"object\",\"properties\":{},\"required\":[]}}}]");

        _mockLlm.Setup(l => l.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse
            {
                Content = "Still thinking...",
                ToolCalls = new List<ToolCall>
                {
                    new ToolCall("call_x", "loop_tool", "{}")
                }
            });

        _mockMcp.Setup(m => m.ExecuteToolAsync("loop_tool", "{}", It.IsAny<CancellationToken>()))
            .ReturnsAsync("loop result");

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("Loop test", null, 1, maxIterations: 3);

        Assert.Equal(3, result.Iterations);
        Assert.True(result.HitMaxIterations);
        Assert.Equal(3, result.ToolResults.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Throws_WhenPromptIsEmpty()
    {
        var executor = CreateExecutor();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            executor.ExecuteAsync("", null, 1));
    }

    [Fact]
    public async Task ExecuteAsync_IncludesSystemInstruction()
    {
        _mockRegistry.Setup(r => r.GetToolDefinitionsForLlamaServer(It.IsAny<string[]>()))
            .Returns("[]");

        _mockLlm.Setup(l => l.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse { Content = "OK" });

        var executor = CreateExecutor();
        await executor.ExecuteAsync("Hello", "Be concise", 1);

        _mockLlm.Verify(l => l.GetResponseAsync(
            It.Is<LLMRequest>(req => req.History[0].Role == "system"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_SetsSlotIdOnRequest()
    {
        _mockRegistry.Setup(r => r.GetToolDefinitionsForLlamaServer(It.IsAny<string[]>()))
            .Returns("[]");

        _mockLlm.Setup(l => l.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse { Content = "done" });

        var executor = CreateExecutor();
        await executor.ExecuteAsync("test", null, 3);

        _mockLlm.Verify(l => l.GetResponseAsync(
            It.Is<LLMRequest>(req => req.ModelSettings != null && req.ModelSettings.Prompt != null && req.ModelSettings.Prompt.SlotId == 3),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_HandlesToolExecutionError()
    {
        _mockRegistry.Setup(r => r.GetToolDefinitionsForLlamaServer(It.IsAny<string[]>()))
            .Returns("[{\"type\":\"function\",\"function\":{\"name\":\"bad_tool\",\"description\":\"fails\",\"parameters\":{\"type\":\"object\",\"properties\":{},\"required\":[]}}}]");

        _mockLlm.SetupSequence(l => l.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse
            {
                Content = "",
                ToolCalls = new List<ToolCall>
                {
                    new ToolCall("call_err", "bad_tool", "{}")
                }
            })
            .ReturnsAsync(new LLMResponse
            {
                Content = "Recovered from error."
            });

        _mockMcp.Setup(m => m.ExecuteToolAsync("bad_tool", "{}", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Tool crashed"));

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("Test error handling", null, 1);

        Assert.Equal("Recovered from error.", result.Content);
        Assert.Single(result.ToolResults);
        Assert.Contains("Error executing tool", result.ToolResults[0].Result);
    }

    [Fact]
    public async Task ExecuteAsync_HandlesLLMException()
    {
        _mockRegistry.Setup(r => r.GetToolDefinitionsForLlamaServer(It.IsAny<string[]>()))
            .Returns("[]");

        _mockLlm.Setup(l => l.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("LLM is down"));

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("test", null, 1);

        Assert.Contains("Error during agent execution", result.Content);
        Assert.Equal(1, result.Iterations);
        Assert.False(result.HitMaxIterations);
    }

    [Fact]
    public async Task ExecuteAsync_FiltersToolsByCategories()
    {
        _mockRegistry.Setup(r => r.GetToolDefinitionsForLlamaServerByCategories(It.IsAny<IEnumerable<string>>()))
            .Returns("[]");

        _mockLlm.Setup(l => l.GetResponseAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse { Content = "done" });

        var executor = CreateExecutor();
        await executor.ExecuteAsync("test", null, 1, new[] { "search", "inspect" });

        _mockRegistry.Verify(r => r.GetToolDefinitionsForLlamaServerByCategories(It.Is<IEnumerable<string>>(cats =>
            cats != null && cats.Count() == 2 && cats.Contains("search"))), Times.Once);
    }
}
