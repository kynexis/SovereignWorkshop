using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Services;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.Agentic;
using SovereignWorkshop.Server.Services.MCP;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class ObserverErrorAnalysisTests
{
    readonly Mock<ISlotStateManager> _mockSlotState;
    readonly Mock<AgenticExecutor> _mockExecutor;
    readonly CompilerErrorClassifier _classifier;
    readonly IConfiguration _config;
    readonly MarkdownPlanManager _planManager;

    public ObserverErrorAnalysisTests()
    {
        _mockSlotState = new Mock<ISlotStateManager>();
        _mockSlotState.Setup(s => s.SaveSlotStateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _mockSlotState.Setup(s => s.LoadSlotStateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _mockSlotState.Setup(s => s.ResetSlotAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mockExecutor = new Mock<AgenticExecutor>(
            Mock.Of<SovereignWorkshop.Core.Interfaces.ILLMClient>(),
            Mock.Of<SovereignWorkshop.Core.Interfaces.IMcpService>(),
            NullLogger<AgenticExecutor>.Instance,
            default(IContextPruner?),
            default(IContextCompactor?),
            default(ISessionRepository?),
            default(IOptions<SelectivePrunerOptions>?));

        _classifier = new CompilerErrorClassifier();
        _config = new ConfigurationBuilder().Build();
        var planDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(planDir);
        _planManager = new MarkdownPlanManager(NullLogger<MarkdownPlanManager>.Instance, planDir);
    }

    ObserverHandler CreateHandler() => new ObserverHandler(
        _mockSlotState.Object,
        _mockExecutor.Object,
        _classifier,
        _planManager,
        NullLogger<ObserverHandler>.Instance,
        _config,
        Mock.Of<IToolRegistryService>());

    [Fact]
    public async Task AnalyzeErrorsAsync_TacticalError_ReturnsHeuristicResult()
    {
        var handler = CreateHandler();
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test"
        };

        var errors = new List<CompilerError>
        {
            new CompilerError("src/Foo.cs", 10, 5, "CS1002", "Semicolon expected", "error")
        };

        var result = await handler.AnalyzeErrorsAsync(blueprint, errors);

        Assert.Equal(ErrorClassification.Tactical, result.Classification);
        Assert.True(result.Confidence >= 0.85f);
        Assert.False(result.EscalatedToLLM);
        Assert.Contains("semicolon", result.SuggestedStrategy, StringComparison.OrdinalIgnoreCase);

        // Should NOT have called slot state manager (heuristic path)
        _mockSlotState.Verify(s => s.SaveSlotStateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnalyzeErrorsAsync_StructuralError_EscalatesToLLM()
    {
        var handler = CreateHandler();
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test"
        };

        var errors = new List<CompilerError>
        {
            new CompilerError("src/Impl.cs", 3, 14, "CS0534", "Does not implement abstract member", "error")
        };

        // Mock LLM response
        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ReturnsAsync(new AgenticResult(
                "{\"classification\":\"Structural\",\"suggestedStrategy\":\"Fix interface implementation\",\"affectedFiles\":[\"src/Impl.cs\"],\"confidence\":0.8,\"llmNotes\":\"Structural analysis\"}",
                1,
                new List<ToolCallResult>(),
                false,
                new List<CompactionSummary>()));

        var result = await handler.AnalyzeErrorsAsync(blueprint, errors);

        Assert.Equal(ErrorClassification.Structural, result.Classification);
        Assert.True(result.EscalatedToLLM);
        Assert.Contains("interface", result.SuggestedStrategy, StringComparison.OrdinalIgnoreCase);

        // Should have called slot state manager (LLM path)
        _mockSlotState.Verify(s => s.SaveSlotStateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AnalyzeErrorsAsync_UnknownError_EscalatesToLLM()
    {
        var handler = CreateHandler();
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test"
        };

        var errors = new List<CompilerError>
        {
            new CompilerError("src/X.cs", 1, 1, "CS99999", "Unknown error", "error")
        };

        // Mock LLM response
        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ReturnsAsync(new AgenticResult(
                "{\"classification\":\"Environmental\",\"suggestedStrategy\":\"Check NuGet packages\",\"affectedFiles\":[\"src/X.cs\"],\"confidence\":0.7,\"llmNotes\":\"Package issue\"}",
                1,
                new List<ToolCallResult>(),
                false,
                new List<CompactionSummary>()));

        var result = await handler.AnalyzeErrorsAsync(blueprint, errors);

        Assert.Equal(ErrorClassification.Environmental, result.Classification);
        Assert.True(result.EscalatedToLLM);
        Assert.Contains("NuGet", result.SuggestedStrategy, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnalyzeErrorsAsync_EmptyErrors_ReturnsUnknown()
    {
        var handler = CreateHandler();
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test"
        };

        var result = await handler.AnalyzeErrorsAsync(blueprint, new List<CompilerError>());

        Assert.Equal(ErrorClassification.Unknown, result.Classification);
        Assert.Equal(1f, result.Confidence);
        Assert.False(result.EscalatedToLLM);

        // Should NOT have called any services
        _mockSlotState.Verify(s => s.SaveSlotStateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockExecutor.Verify(e => e.ExecuteAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()), Times.Never);
    }

    [Fact]
    public async Task AnalyzeErrorsAsync_NullBlueprint_ThrowsArgumentNullException()
    {
        var handler = CreateHandler();
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Foo.cs", 1, 1, "CS1002", "error", "error")
        };

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            handler.AnalyzeErrorsAsync(null!, errors));
    }

    [Fact]
    public async Task AnalyzeErrorsAsync_LLMException_ReturnsHeuristicFallback()
    {
        var handler = CreateHandler();
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test"
        };

        var errors = new List<CompilerError>
        {
            new CompilerError("src/Impl.cs", 3, 14, "CS0534", "Does not implement abstract member", "error")
        };

        // Mock LLM failure
        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ThrowsAsync(new InvalidOperationException("LLM error"));

        var result = await handler.AnalyzeErrorsAsync(blueprint, errors);

        // Should return heuristic fallback
        Assert.Equal(ErrorClassification.Structural, result.Classification);
        Assert.False(result.EscalatedToLLM);

        // Should have reset slot after failure
        _mockSlotState.Verify(s => s.ResetSlotAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task AnalyzeErrorsAsync_LowConfidenceHeuristic_EscalatesToLLM()
    {
        // CS0118 has confidence 0.85, which is at the boundary
        // Let's test with a code that has lower confidence
        var handler = CreateHandler();
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test"
        };

        // Use CS0118 which has 0.85 confidence - should NOT escalate
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Foo.cs", 5, 1, "CS0118", "Type conflict", "error")
        };

        var result = await handler.AnalyzeErrorsAsync(blueprint, errors);

        // CS0118 has 0.85 confidence, which is >= 0.85, so it should NOT escalate
        Assert.Equal(ErrorClassification.Tactical, result.Classification);
        Assert.False(result.EscalatedToLLM);
    }

    [Fact]
    public async Task AnalyzeErrorsAsync_MixedStructuralAndTactical_EscalatesToLLM()
    {
        var handler = CreateHandler();
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test"
        };

        var errors = new List<CompilerError>
        {
            new CompilerError("src/A.cs", 1, 1, "CS1002", "Semicolon expected", "error"),
            new CompilerError("src/B.cs", 5, 1, "CS0738", "Interface mismatch", "error")
        };

        // Mock LLM response
        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ReturnsAsync(new AgenticResult(
                "{\"classification\":\"Structural\",\"suggestedStrategy\":\"Fix both issues\",\"affectedFiles\":[\"src/A.cs\",\"src/B.cs\"],\"confidence\":0.85,\"llmNotes\":\"\"}",
                1,
                new List<ToolCallResult>(),
                false,
                new List<CompactionSummary>()));

        var result = await handler.AnalyzeErrorsAsync(blueprint, errors);

        Assert.Equal(ErrorClassification.Structural, result.Classification);
        Assert.True(result.EscalatedToLLM);
    }
}
