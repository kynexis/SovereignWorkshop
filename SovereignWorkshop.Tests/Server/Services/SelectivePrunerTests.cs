using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Server.Services.Agentic;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class SelectivePrunerTests
{
    readonly SelectivePruner _pruner;
    readonly SelectivePrunerOptions _options;

    public SelectivePrunerTests()
    {
        _options = new SelectivePrunerOptions
        {
            CompactionThresholdTokens = 85_000,
            MaxOutputChars = 3_000
        };
        var mockLogger = new Mock<ILogger<SelectivePruner>>();
        _pruner = new SelectivePruner(Options.Create(_options), mockLogger.Object);
    }

    [Fact]
    public void EstimateTokens_ReturnsZero_ForNullHistory()
    {
        Assert.Equal(0, _pruner.EstimateTokens(null!));
    }

    [Fact]
    public void EstimateTokens_ReturnsZero_ForEmptyHistory()
    {
        Assert.Equal(0, _pruner.EstimateTokens(new List<LLMMessage>()));
    }

    [Fact]
    public void EstimateTokens_CalculatesCharDividedBy4()
    {
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "user", Content = "Hello world" },  // 11 chars
            new LLMMessage { Role = "assistant", Content = "Hi there!" },  // 9 chars
        };

        var tokens = _pruner.EstimateTokens(history);
        Assert.Equal(5, tokens);  // (11 + 9) / 4 = 5
    }

    [Fact]
    public void EstimateTokens_SumsAllMessages()
    {
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "user", Content = new string('a', 1000) },
            new LLMMessage { Role = "assistant", Content = new string('b', 2000) },
            new LLMMessage { Role = "tool", Content = new string('c', 3000) },
        };

        var tokens = _pruner.EstimateTokens(history);
        Assert.Equal(1500, tokens);  // (1000 + 2000 + 3000) / 4 = 1500
    }

    [Fact]
    public void Prune_DoesNotPrune_SmallToolOutput()
    {
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "tool", Content = "[tool:read_file|args:{\"path\":\"foo.cs\"}]\nSmall content." },
        };

        var pruned = _pruner.Prune(history, _options.MaxOutputChars);
        Assert.Equal(0, pruned);
        Assert.Contains("Small content", history[0].Content.ToString());
    }

    [Fact]
    public void Prune_ReplacesLargeToolOutput_WithAnchor()
    {
        var largeOutput = new string('x', 5_000);
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "tool", Content = $"[tool:read_file|args:{{\"path\":\"foo.cs\"}}]\n{largeOutput}" },
        };

        var pruned = _pruner.Prune(history, _options.MaxOutputChars);
        Assert.Equal(1, pruned);
        Assert.DoesNotContain(largeOutput, history[0].Content.ToString());
        Assert.Contains("[Output pruned by context manager", history[0].Content.ToString());
        Assert.Contains("[tool:read_file|args:{\"path\":\"foo.cs\"}]", history[0].Content.ToString());
    }

    [Fact]
    public void Prune_SkipsNonToolMessages()
    {
        var largeContent = new string('x', 5_000);
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "user", Content = largeContent },
            new LLMMessage { Role = "assistant", Content = largeContent },
            new LLMMessage { Role = "system", Content = largeContent },
        };

        var pruned = _pruner.Prune(history, _options.MaxOutputChars);
        Assert.Equal(0, pruned);
        Assert.All(history, msg => Assert.Equal(largeContent, msg.Content));
    }

    [Fact]
    public void Prune_SkipsAlreadyPrunedMessages()
    {
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "tool", Content = "[tool:read_file|args:{}]\n[Output pruned by context manager. Re-run tool if full output is needed.]" },
        };

        var pruned = _pruner.Prune(history, 0);
        Assert.Equal(0, pruned);
    }

    [Fact]
    public void Prune_SkipsToolMessagesWithoutMetadataPrefix()
    {
        var largeOutput = new string('x', 5_000);
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "tool", Content = largeOutput },  // No metadata prefix
        };

        var pruned = _pruner.Prune(history, _options.MaxOutputChars);
        Assert.Equal(0, pruned);
    }

    [Fact]
    public void Prune_OnlyPrunesToolMessagesAboveThreshold()
    {
        var largeOutput = new string('x', 5_000);
        var smallOutput = "Small result";
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "user", Content = "Do something" },
            new LLMMessage { Role = "assistant", Content = "Let me check" },
            new LLMMessage { Role = "tool", Content = $"[tool:read_file|args:{{\"path\":\"a.cs\"}}]\n{largeOutput}" },
            new LLMMessage { Role = "assistant", Content = "Now checking another" },
            new LLMMessage { Role = "tool", Content = $"[tool:grep|args:{{\"pattern\":\"foo\"}}]\n{smallOutput}" },
        };

        var pruned = _pruner.Prune(history, _options.MaxOutputChars);
        Assert.Equal(1, pruned);

        // User and assistant messages unchanged
        Assert.Equal("Do something", history[0].Content);
        Assert.Equal("Let me check", history[1].Content);
        Assert.Equal("Now checking another", history[3].Content);

        // Large tool output pruned
        Assert.Contains("[Output pruned by context manager", history[2].Content.ToString());

        // Small tool output preserved
        Assert.Contains(smallOutput, history[4].Content.ToString());
    }

    [Fact]
    public void Prune_UsesDefaultMaxOutputChars_WhenZeroPassed()
    {
        var outputAtDefault = new string('x', 3_001);  // Just over default 3000
        var history = new List<LLMMessage>
        {
            new LLMMessage { Role = "tool", Content = $"[tool:test|args:{{}}]\n{outputAtDefault}" },
        };

        var pruned = _pruner.Prune(history, 0);  // 0 means use default
        Assert.Equal(1, pruned);
    }

    [Fact]
    public void Prune_ReturnsZero_ForNullHistory()
    {
        Assert.Equal(0, _pruner.Prune(null!, _options.MaxOutputChars));
    }

    [Fact]
    public void Prune_ReturnsZero_ForEmptyHistory()
    {
        Assert.Equal(0, _pruner.Prune(new List<LLMMessage>(), _options.MaxOutputChars));
    }
}
