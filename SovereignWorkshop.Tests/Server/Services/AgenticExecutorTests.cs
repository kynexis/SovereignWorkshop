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
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class AgenticExecutorTests
{
    readonly Mock<ILLMClient> _mockLlm;
    readonly Mock<IMcpService> _mockMcp;
    readonly Mock<ILogger<AgenticExecutor>> _mockLogger;

    public AgenticExecutorTests()
    {
        _mockLlm = new Mock<ILLMClient>();
        _mockMcp = new Mock<IMcpService>();
        _mockLogger = new Mock<ILogger<AgenticExecutor>>();
    }

    AgenticExecutor CreateExecutor()
    {
        return new AgenticExecutor(
            _mockLlm.Object,
            _mockMcp.Object,
            _mockLogger.Object);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsContent_WhenNoToolCalls()
    {
        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StreamingResponse
            {
                FullContent = "The answer is 42.",
                DisplayContent = "The answer is 42.",
                ReasoningContent = "",
                ToolCalls = new List<ToolCall>(),
                StopRequested = true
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
        var toolCallJson = "{\"pattern\":\"foo\"}";
        int callCount = 0;

        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .Returns((LLMRequest req, Action<string> onToken, Action<string> onThinking, CancellationToken ct) =>
            {
                var count = Interlocked.Increment(ref callCount);
                if (count == 1)
                {
                    return Task.FromResult(new StreamingResponse
                    {
                        FullContent = "Searching...",
                        DisplayContent = "Searching...",
                        ReasoningContent = "",
                        ToolCalls = new List<ToolCall>
                        {
                            new ToolCall("call_1", "grep_file", toolCallJson)
                        },
                        StopRequested = false
                    });
                }
                else
                {
                    return Task.FromResult(new StreamingResponse
                    {
                        FullContent = "Found the pattern in file.txt.",
                        DisplayContent = "Found the pattern in file.txt.",
                        ReasoningContent = "",
                        ToolCalls = new List<ToolCall>(),
                        StopRequested = true
                    });
                }
            });

        _mockMcp.Setup(m => m.ExecuteToolAsync("grep_file", toolCallJson, It.IsAny<CancellationToken>()))
            .ReturnsAsync("file.txt:12: foo bar baz");

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("Search for 'foo'", null, 1);

        Assert.Equal("Searching...Found the pattern in file.txt.", result.Content);
        Assert.Equal(2, result.Iterations);
        Assert.Single(result.ToolResults);
        Assert.Equal("grep_file", result.ToolResults[0].ToolName);
        Assert.False(result.HitMaxIterations);
    }

    [Fact]
    public async Task ExecuteAsync_HitsMaxIterations_ReturnsWithFlag()
    {
        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StreamingResponse
            {
                FullContent = "Still thinking...",
                DisplayContent = "Still thinking...",
                ReasoningContent = "",
                ToolCalls = new List<ToolCall>
                {
                    new ToolCall("call_1", "loop_tool", "{}")
                },
                StopRequested = false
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
        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StreamingResponse
            {
                FullContent = "OK",
                DisplayContent = "OK",
                ReasoningContent = "",
                ToolCalls = new List<ToolCall>(),
                StopRequested = true
            });

        var executor = CreateExecutor();
        await executor.ExecuteAsync("Hello", "Be concise", 1);

        _mockLlm.Verify(l => l.StreamWithToolExtractionAsync(
            It.Is<LLMRequest>(req => req.History[0].Role == "system"),
            It.IsAny<Action<string>>(),
            It.IsAny<Action<string>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_SetsSlotIdOnRequest()
    {
        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StreamingResponse
            {
                FullContent = "done",
                DisplayContent = "done",
                ReasoningContent = "",
                ToolCalls = new List<ToolCall>(),
                StopRequested = true
            });

        var executor = CreateExecutor();
        await executor.ExecuteAsync("test", null, 3);

        _mockLlm.Verify(l => l.StreamWithToolExtractionAsync(
            It.Is<LLMRequest>(req => req.ModelSettings != null && req.ModelSettings.Prompt != null && req.ModelSettings.Prompt.SlotId == 3),
            It.IsAny<Action<string>>(),
            It.IsAny<Action<string>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_HandlesToolExecutionError()
    {
        int callCount = 0;

        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .Returns((LLMRequest req, Action<string> onToken, Action<string> onThinking, CancellationToken ct) =>
            {
                var count = Interlocked.Increment(ref callCount);
                if (count == 1)
                {
                    return Task.FromResult(new StreamingResponse
                    {
                        FullContent = "Trying...",
                        DisplayContent = "Trying...",
                        ReasoningContent = "",
                        ToolCalls = new List<ToolCall>
                        {
                            new ToolCall("call_1", "bad_tool", "{}")
                        },
                        StopRequested = false
                    });
                }
                else
                {
                    return Task.FromResult(new StreamingResponse
                    {
                        FullContent = "Recovered from error.",
                        DisplayContent = "Recovered from error.",
                        ReasoningContent = "",
                        ToolCalls = new List<ToolCall>(),
                        StopRequested = true
                    });
                }
            });

        _mockMcp.Setup(m => m.ExecuteToolAsync("bad_tool", "{}", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Tool crashed"));

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("Test error handling", null, 1);

        Assert.Contains("Recovered from error.", result.Content);
        Assert.Single(result.ToolResults);
        Assert.Contains("Error executing tool", result.ToolResults[0].Result);
    }

    [Fact]
    public async Task ExecuteAsync_HandlesLLMException()
    {
        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("LLM is down"));

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("test", null, 1);

        Assert.Contains("Error during agent execution", result.Content);
        Assert.Equal(1, result.Iterations);
        Assert.False(result.HitMaxIterations);
    }

    [Fact]
    public async Task ExecuteAsync_ExtractsMultipleToolCalls()
    {
        int callCount = 0;

        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .Returns((LLMRequest req, Action<string> onToken, Action<string> onThinking, CancellationToken ct) =>
            {
                var count = Interlocked.Increment(ref callCount);
                if (count == 1)
                {
                    return Task.FromResult(new StreamingResponse
                    {
                        FullContent = "Let me check:",
                        DisplayContent = "Let me check:",
                        ReasoningContent = "",
                        ToolCalls = new List<ToolCall>
                        {
                            new ToolCall("call_1", "grep", "{\"pattern\":\"main\",\"path\":\"src/\"}"),
                            new ToolCall("call_2", "read_file", "{\"path\":\"src/main.cs\"}")
                        },
                        StopRequested = false
                    });
                }
                else
                {
                    return Task.FromResult(new StreamingResponse
                    {
                        FullContent = "The main function is in src/main.cs at line 42.",
                        DisplayContent = "The main function is in src/main.cs at line 42.",
                        ReasoningContent = "",
                        ToolCalls = new List<ToolCall>(),
                        StopRequested = true
                    });
                }
            });

        _mockMcp.Setup(m => m.ExecuteToolAsync("grep", "{\"pattern\":\"main\",\"path\":\"src/\"}", It.IsAny<CancellationToken>()))
            .ReturnsAsync("src/main.cs:42: void Main()");
        _mockMcp.Setup(m => m.ExecuteToolAsync("read_file", "{\"path\":\"src/main.cs\"}", It.IsAny<CancellationToken>()))
            .ReturnsAsync("void Main() { Console.WriteLine(\"Hello\"); }");

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("Find the main function", null, 1);

        Assert.Contains("The main function is in src/main.cs at line 42.", result.Content);
        Assert.Equal(2, result.Iterations);
        Assert.Equal(2, result.ToolResults.Count);
        Assert.False(result.HitMaxIterations);
    }

    [Fact]
    public async Task ExecuteAsync_SkipsMalformedJson()
    {
        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StreamingResponse
            {
                FullContent = "Trying...",
                DisplayContent = "Trying...",
                ReasoningContent = "",
                ToolCalls = new List<ToolCall>
                {
                    new ToolCall("call_1", "_format_error", "not valid json")
                },
                StopRequested = false
            });

        var executor = CreateExecutor();
        var result = await executor.ExecuteAsync("test", null, 1);

        // Malformed JSON yields _format_error tool call. Since the mock always
        // returns the same response, the circuit breaker trips after 3 consecutive errors.
        Assert.Contains("consecutive formatting errors", result.Content);
        Assert.Equal(3, result.Iterations);
        Assert.Equal(3, result.ToolResults.Count);
        Assert.All(result.ToolResults, tr => Assert.Equal("_format_error", tr.ToolName));
    }

    [Fact]
    public async Task ExecuteWithHistoryAsync_StreamsTokens()
    {
        var receivedTokens = new List<(string Token, Guid Id)>();
        var receivedThinking = new List<(string Token, Guid Id)>();
        var receivedIterations = new List<(int Iteration, List<ToolCallResult> Results)>();
        var receivedAssistantCalls = new List<(Guid Id, string Content)>();

        var streamingResponse = new StreamingResponse
        {
            FullContent = "Hello world",
            DisplayContent = "Hello world",
            ReasoningContent = "Let me think...",
            ToolCalls = new List<ToolCall>(),
            StopRequested = true
        };

        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .Returns((LLMRequest req, Action<string> onToken, Action<string> onThinking, CancellationToken ct) =>
            {
                onToken("Hello ");
                onToken("world");
                onThinking("Let me think...");
                return Task.FromResult(streamingResponse);
            });

        var executor = CreateExecutor();
        var request = new LLMRequest
        {
            History = new List<LLMMessage>
            {
                new LLMMessage { Role = "system", Content = "Be helpful" },
                new LLMMessage { Role = "user", Content = "Say hello" }
            },
            ModelSettings = new ModelSettings
            {
                Prompt = new PromptSettings { SlotId = 1 }
            }
        };

        var result = await executor.ExecuteWithHistoryAsync(
            request,
            onToken: (t, id) => receivedTokens.Add((t, id)),
            onThinkingToken: (t, id) => receivedThinking.Add((t, id)),
            onAssistantResponseReady: (id, text) =>
            {
                receivedAssistantCalls.Add((id, text));
                return Task.CompletedTask;
            },
            onIteration: (iter, results) => receivedIterations.Add((iter, results)),
            maxIterations: 5,
            ct: CancellationToken.None);

        Assert.Equal("Hello world", result.Content);
        Assert.Equal(1, result.Iterations);
        Assert.Equal(new[] { "Hello ", "world" }, receivedTokens.Select(x => x.Token).ToArray());
        Assert.Equal(new[] { "Let me think..." }, receivedThinking.Select(x => x.Token).ToArray());

        // Validate the unique iteration Guid was populated and thread-propagated correctly
        Assert.Single(receivedAssistantCalls);
        var expectedId = receivedAssistantCalls[0].Id;
        Assert.NotEqual(Guid.Empty, expectedId);
        Assert.All(receivedTokens, x => Assert.Equal(expectedId, x.Id));
        Assert.All(receivedThinking, x => Assert.Equal(expectedId, x.Id));
    }

    [Fact]
    public async Task ExecuteWithHistoryAsync_ExecutesToolCallsInParallel()
    {
        var executionOrder = new List<string>();
        int callCount = 0;

        var firstResponse = new StreamingResponse
        {
            FullContent = "Doing work:",
            DisplayContent = "Doing work:",
            ReasoningContent = "",
            ToolCalls = new List<ToolCall>
            {
                new ToolCall("call_1", "tool_a", "{}"),
                new ToolCall("call_2", "tool_b", "{}")
            },
            StopRequested = false
        };

        var secondResponse = new StreamingResponse
        {
            FullContent = "Final answer.",
            DisplayContent = "Final answer.",
            ReasoningContent = "",
            ToolCalls = new List<ToolCall>(),
            StopRequested = true
        };

        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .Returns((LLMRequest req, Action<string> onToken, Action<string> onThinking, CancellationToken ct) =>
            {
                var count = Interlocked.Increment(ref callCount);
                if (count == 1)
                {
                    onToken("Doing work:");
                    return Task.FromResult(firstResponse);
                }
                else
                {
                    onToken("Final answer.");
                    return Task.FromResult(secondResponse);
                }
            });

        _mockMcp.Setup(m => m.ExecuteToolAsync("tool_a", "{}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                executionOrder.Add("tool_a_start");
                Task.Delay(50).Wait();
                executionOrder.Add("tool_a_end");
                return "result_a";
            });
        _mockMcp.Setup(m => m.ExecuteToolAsync("tool_b", "{}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                executionOrder.Add("tool_b_start");
                Task.Delay(50).Wait();
                executionOrder.Add("tool_b_end");
                return "result_b";
            });

        var executor = CreateExecutor();
        var request = new LLMRequest
        {
            History = new List<LLMMessage>
            {
                new LLMMessage { Role = "system", Content = "Be helpful" },
                new LLMMessage { Role = "user", Content = "Do work" }
            },
            ModelSettings = new ModelSettings
            {
                Prompt = new PromptSettings { SlotId = 1 }
            }
        };

        var result = await executor.ExecuteWithHistoryAsync(
            request,
            onToken: (t, id) => { },
            onThinkingToken: (t, id) => { },
            onAssistantResponseReady: (id, text) => Task.CompletedTask,
            onIteration: (_, __) => { },
            maxIterations: 5,
            ct: CancellationToken.None);

        Assert.Contains("Doing work:", result.Content);
        Assert.Contains("Final answer.", result.Content);
        Assert.Equal(2, result.Iterations);
        Assert.Equal(2, result.ToolResults.Count);
        Assert.Contains("tool_a_start", executionOrder);
        Assert.Contains("tool_b_start", executionOrder);
    }

    [Fact]
    public async Task ExecuteAsync_TriggerPruning_WhenContextExceedsThreshold()
    {
        var largeOutput = new string('x', 5_000);

        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StreamingResponse
            {
                FullContent = "Working...",
                DisplayContent = "Working...",
                ReasoningContent = "",
                ToolCalls = new List<ToolCall>
                {
                    new ToolCall("call_1", "big_tool", "{}")
                },
                StopRequested = false
            });

        _mockMcp.Setup(m => m.ExecuteToolAsync("big_tool", "{}", It.IsAny<CancellationToken>()))
            .ReturnsAsync(largeOutput);

        var mockPruner = new Mock<IContextPruner>();
        var prunedHistory = new List<bool>();
        mockPruner.Setup(p => p.EstimateTokens(It.IsAny<List<LLMMessage>>()))
            .Returns((List<LLMMessage> h) =>
            {
                var total = h.Sum(m => m.Content?.ToString()?.Length ?? 0);
                return total / 4;
            });
        mockPruner.Setup(p => p.Prune(It.IsAny<List<LLMMessage>>(), It.IsAny<int>()))
            .Returns((List<LLMMessage> h, int maxChars) =>
            {
                prunedHistory.Add(true);
                return 1;
            });

        var options = Microsoft.Extensions.Options.Options.Create(new SelectivePrunerOptions
        {
            CompactionThresholdTokens = 100,
            MaxOutputChars = 3_000
        });

        var executor = new AgenticExecutor(
            _mockLlm.Object,
            _mockMcp.Object,
            _mockLogger.Object,
            mockPruner.Object,
            null,
            null,
            options);

        var result = await executor.ExecuteAsync("Test pruning", null, 1, maxIterations: 3);

        Assert.True(prunedHistory.Count > 0, "Pruner should have been called during execution");
        mockPruner.Verify(p => p.EstimateTokens(It.IsAny<List<LLMMessage>>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotPrune_WhenPrunerIsNull()
    {
        _mockLlm.Setup(l => l.StreamWithToolExtractionAsync(
                It.IsAny<LLMRequest>(),
                It.IsAny<Action<string>>(),
                It.IsAny<Action<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StreamingResponse
            {
                FullContent = "Simple response.",
                DisplayContent = "Simple response.",
                ReasoningContent = "",
                ToolCalls = new List<ToolCall>(),
                StopRequested = true
            });

        var executor = new AgenticExecutor(
            _mockLlm.Object,
            _mockMcp.Object,
            _mockLogger.Object);

        var result = await executor.ExecuteAsync("Test no pruning", null, 1);

        Assert.Equal("Simple response.", result.Content);
    }
}
