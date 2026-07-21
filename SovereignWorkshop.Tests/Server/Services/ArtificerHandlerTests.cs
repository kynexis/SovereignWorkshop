using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.LLM;
using SovereignWorkshop.Core.Services;
using SovereignWorkshop.Server.Services.Agentic;
using SovereignWorkshop.Server.Repositories;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.MCP;
using SovereignWorkshop.Tests.Fakes;
using SovereignWorkshop.Tests.Helpers;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

[Collection("ArtificerHandlerCollection")]
public class ArtificerHandlerTests : IDisposable
{
    readonly Guid testBlueprintId;
    readonly Mock<AgenticExecutor> _mockExecutor;
    readonly Mock<ISlotStateManager> _mockSlotState;
    readonly Mock<ISessionStateTracker> _mockCheckpoint;
    readonly FocusChainEngine _focusChain;
    readonly Mock<IHubContext<ChatHub>> _mockHub;
    readonly ListLogger<ArtificerHandler> _logger;
    readonly IConfiguration _config;
    readonly MarkdownPlanManager _planManager;
    readonly Mock<IObserverHandler> _mockObserver;

    public ArtificerHandlerTests()
    {
        testBlueprintId = Guid.NewGuid();
        _mockExecutor = new Mock<AgenticExecutor>(
            Mock.Of<ILLMClient>(),
            Mock.Of<IMcpService>(),
            Mock.Of<ILogger<AgenticExecutor>>(),
            default(IContextPruner?),
            default(IContextCompactor?),
            default(ISessionRepository?),
            default(IOptions<SelectivePrunerOptions>?));
        _mockSlotState = new Mock<ISlotStateManager>();
        _mockCheckpoint = new Mock<ISessionStateTracker>();
        var planDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(planDir);
        _planManager = new MarkdownPlanManager(new ListLogger<MarkdownPlanManager>(), planDir);
        _focusChain = new FocusChainEngine(Mock.Of<ILogger<FocusChainEngine>>(), _planManager);
        _mockHub = new Mock<IHubContext<ChatHub>>(MockBehavior.Loose);
        _mockObserver = new Mock<IObserverHandler>();
        _mockObserver.Setup(o => o.ReviewMilestoneChangesAsync(
                It.IsAny<int>(), It.IsAny<string>(), It.IsAny<List<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MilestoneReviewResult(true, "", new List<string>()));
        _mockObserver.Setup(o => o.ReviewFullExecutionAsync(
                It.IsAny<ActiveBlueprintState>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExecutionReviewResult(true, "", new List<string>(), new Dictionary<int, string>(), false));
        _logger = new ListLogger<ArtificerHandler>();
        _config = SharedMocks.CreateConfiguration(new Dictionary<string, string?>
        {
            { "LlamaServer:Local:SlotSavePath", Path.Combine(Path.GetTempPath(), "slot-snapshots-test") }
        });

        CleanupBlueprintAsync();
    }

    public void Dispose()
    {
        CleanupBlueprintAsync();
    }

    ArtificerHandler CreateHandler() => new ArtificerHandler(
        _mockExecutor.Object,
        _mockSlotState.Object,
        _mockCheckpoint.Object,
        _focusChain,
        _mockObserver.Object,
        _planManager,
        _mockHub.Object,
        _logger,
        _config,
        Mock.Of<IToolRegistryService>(),
        Mock.Of<IExecutionArchiver>());

    async Task WriteBlueprintAsync(ActiveBlueprintState blueprint)
    {
        // Write milestones to TODO.md
        await _planManager.WritePlanAsync(blueprint.Milestones);

        // Write metadata to execution_metadata.json
        var metadata = new ExecutionMetadata
        {
            BlueprintId = blueprint.BlueprintId,
            MasterObjective = blueprint.MasterObjective,
            TargetProject = blueprint.TargetProject ?? "",
            IsGrounded = blueprint.IsGrounded,
            EditEntropyCounter = blueprint.EditEntropyCounter,
            SameErrorRecursionCount = blueprint.SameErrorRecursionCount,
            LastCompilerErrorMessage = blueprint.LastCompilerErrorMessage,
            RequiresHumanIntervention = blueprint.RequiresHumanIntervention,
            DirtyFiles = blueprint.DirtyFiles,
            LastModifiedFilePath = blueprint.LastModifiedFilePath,
            IdentifiedBlockers = blueprint.IdentifiedBlockers ?? new List<ActiveBlocker>()
        };
        await _planManager.WriteMetadataAsync(metadata);
    }

    Task CleanupBlueprintAsync()
    {
        return _planManager.CleanupAsync();
    }

    ActiveBlueprintState CreateTestBlueprint(
        bool isGrounded = true,
        bool requiresHumanIntervention = false,
        List<StateMilestone>? milestones = null)
    {
        return new ActiveBlueprintState
        {
            BlueprintId = testBlueprintId,
            MasterObjective = "Test objective",
            IsGrounded = isGrounded,
            RequiresHumanIntervention = requiresHumanIntervention,
            Milestones = milestones ?? new List<StateMilestone>
            {
                new StateMilestone
                {
                    Order = 1,
                    Description = "Test milestone",
                    Status = MilestoneStatus.Pending,
                    Steps = new List<TechnicalStep>
                    {
                        new TechnicalStep
                        {
                            StepOrder = 1,
                            Description = "Test step",
                            Status = StepStatus.Pending,
                            TargetFilePaths = new List<string> { "/tmp/test.cs" },
                            VerificationConstraint = "Build succeeds"
                        }
                    }
                }
            }
        };
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_BlueprintNotFound_ReturnsFailure()
    {
        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(Guid.NewGuid(), 1, null);

        Assert.False(result.Success);
        Assert.Equal("Blueprint not found", result.Error);
        Assert.Null(result.FinalState);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_HumanIntervention_ReturnsFailure()
    {
        var blueprint = CreateTestBlueprint(requiresHumanIntervention: true);
        await WriteBlueprintAsync(blueprint);

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 1, null);

        Assert.False(result.Success);
        Assert.Equal("Blueprint requires human intervention", result.Error);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_MilestoneNotFound_ReturnsFailure()
    {
        var blueprint = CreateTestBlueprint();
        await WriteBlueprintAsync(blueprint);

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 99, null);

        Assert.False(result.Success);
        Assert.Equal("Milestone 99 not found", result.Error);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_AlreadyCompleted_Skips()
    {
        var blueprint = CreateTestBlueprint();
        blueprint.Milestones[0].Status = MilestoneStatus.Completed;
        blueprint.Milestones[0].Steps[0].Status = StepStatus.Completed;
        await WriteBlueprintAsync(blueprint);

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 1, null);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteFullBlueprintAsync_BlueprintNotFound_ReturnsFailure()
    {
        var handler = CreateHandler();
        var result = await handler.ExecuteFullBlueprintAsync(Guid.NewGuid(), null);

        Assert.False(result.Success);
        Assert.Equal("Blueprint not found", result.Error);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteFullBlueprintAsync_NotGrounded_ReturnsFailure()
    {
        var blueprint = CreateTestBlueprint(isGrounded: false);
        await WriteBlueprintAsync(blueprint);

        var handler = CreateHandler();
        var result = await handler.ExecuteFullBlueprintAsync(testBlueprintId, null);

        Assert.False(result.Success);
        Assert.Contains("not grounded", result.Error);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteFullBlueprintAsync_HumanIntervention_ReturnsFailure()
    {
        var blueprint = CreateTestBlueprint(requiresHumanIntervention: true);
        await WriteBlueprintAsync(blueprint);

        var handler = CreateHandler();
        var result = await handler.ExecuteFullBlueprintAsync(testBlueprintId, null);

        Assert.False(result.Success);
        Assert.Equal("Blueprint requires human intervention", result.Error);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task RollbackMilestoneAsync_BlueprintNotFound_DoesNotThrow()
    {
        var handler = CreateHandler();
        await handler.RollbackMilestoneAsync(Guid.NewGuid(), null);

        // Should not throw
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task RollbackMilestoneAsync_NoActiveMilestone_LogsWarning()
    {
        var blueprint = CreateTestBlueprint();
        blueprint.Milestones[0].Status = MilestoneStatus.Completed;
        await WriteBlueprintAsync(blueprint);

        var handler = CreateHandler();
        await handler.RollbackMilestoneAsync(testBlueprintId, null);

        Assert.Contains(_logger.LogEntries, e => e.Contains("no active milestone to rollback"));
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task RollbackMilestoneAsync_ActiveMilestone_RevertsAndResets()
    {
        var blueprint = CreateTestBlueprint();
        blueprint.Milestones[0].Status = MilestoneStatus.Active;
        blueprint.Milestones[0].Steps[0].Status = StepStatus.Active;
        blueprint.EditEntropyCounter = 5;
        blueprint.SameErrorRecursionCount = 2;
        blueprint.LastCompilerErrorMessage = "CS0103: error";
        blueprint.DirtyFiles.Add("/tmp/test.cs");
        await WriteBlueprintAsync(blueprint);

        _mockCheckpoint.Setup(c => c.RevertToCachedStateAsync(testBlueprintId))
            .Returns(Task.CompletedTask);

        var handler = CreateHandler();
        await handler.RollbackMilestoneAsync(testBlueprintId, null);

        // Verify checkpoint revert was called
        _mockCheckpoint.Verify(c => c.RevertToCachedStateAsync(testBlueprintId), Times.Once);

        // Verify blueprint state was reset
        var persisted = await LoadBlueprintAsync();
        Assert.NotNull(persisted);
        Assert.Equal(MilestoneStatus.Pending, persisted.Milestones[0].Status);
        Assert.Equal(0, persisted.EditEntropyCounter);
        Assert.Equal(0, persisted.SameErrorRecursionCount);
        Assert.Null(persisted.LastCompilerErrorMessage);
        Assert.Empty(persisted.DirtyFiles);

        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task RedoMilestoneAsync_BlueprintNotFound_DoesNotThrow()
    {
        var handler = CreateHandler();
        await handler.RedoMilestoneAsync(Guid.NewGuid(), null);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task RedoMilestoneAsync_PendingMilestone_BecomesActive()
    {
        var blueprint = CreateTestBlueprint();
        blueprint.Milestones[0].Status = MilestoneStatus.Pending;
        blueprint.Milestones[0].Order = 3;
        blueprint.Milestones[0].Description = "Test milestone";
        await WriteBlueprintAsync(blueprint);

        _mockCheckpoint.Setup(c => c.RedoLastDeltaAsync(testBlueprintId))
            .Returns(Task.CompletedTask);

        var handler = CreateHandler();
        await handler.RedoMilestoneAsync(testBlueprintId, null);

        _mockCheckpoint.Verify(c => c.RedoLastDeltaAsync(testBlueprintId), Times.Once);

        var persisted = await LoadBlueprintAsync();
        Assert.NotNull(persisted);
        Assert.Equal(MilestoneStatus.Active, persisted.Milestones[0].Status);

        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_CachesCheckpointBeforeExecution()
    {
        var blueprint = CreateTestBlueprint();
        await WriteBlueprintAsync(blueprint);

        _mockCheckpoint.Setup(c => c.CacheMilestoneStateAsync(testBlueprintId, It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);

        // Setup executor to return success with a successful build
        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ReturnsAsync(new AgenticResult(
                "{\"success\": true, \"notes\": \"done\"}",
                1,
                new List<ToolCallResult>
                {
                    new ToolCallResult("call_1", "run_build", "{}",
                        "{\"success\": true, \"errors\": [], \"warnings\": [], \"duration_ms\": 100}")
                },
                false,
                new List<CompactionSummary>()));

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 1, null);

        _mockCheckpoint.Verify(c => c.CacheMilestoneStateAsync(testBlueprintId, It.IsAny<IEnumerable<string>>()), Times.Once);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_Success_CommitsCheckpoint()
    {
        var blueprint = CreateTestBlueprint();
        await WriteBlueprintAsync(blueprint);

        _mockCheckpoint.Setup(c => c.CacheMilestoneStateAsync(testBlueprintId, It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);
        _mockCheckpoint.Setup(c => c.CommitMilestoneAsync(testBlueprintId))
            .Returns(Task.CompletedTask);

        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ReturnsAsync(new AgenticResult(
                "{\"success\": true, \"notes\": \"done\"}",
                1,
                new List<ToolCallResult>
                {
                    new ToolCallResult("call_1", "run_build", "{}",
                        "{\"success\": true, \"errors\": [], \"warnings\": [], \"duration_ms\": 100}")
                },
                false,
                new List<CompactionSummary>()));

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 1, null);

        Assert.True(result.Success);
        _mockCheckpoint.Verify(c => c.CommitMilestoneAsync(testBlueprintId), Times.Once);

        // Verify milestone is marked completed
        var persisted = await LoadBlueprintAsync();
        Assert.NotNull(persisted);
        Assert.Equal(MilestoneStatus.Completed, persisted.Milestones[0].Status);

        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteFullBlueprintAsync_AllCompleted_ReturnsSuccess()
    {
        var blueprint = CreateTestBlueprint();
        blueprint.Milestones[0].Status = MilestoneStatus.Completed;
        blueprint.Milestones[0].Steps[0].Status = StepStatus.Completed;
        await WriteBlueprintAsync(blueprint);

        var handler = CreateHandler();
        var result = await handler.ExecuteFullBlueprintAsync(testBlueprintId, null);

        Assert.True(result.Success);
        Assert.Equal(1, result.CompletedMilestones);
        Assert.Equal(1, result.TotalMilestones);
        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_Cancellation_SkipsSteps()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();

        var blueprint = CreateTestBlueprint();
        await WriteBlueprintAsync(blueprint);

        _mockCheckpoint.Setup(c => c.CacheMilestoneStateAsync(testBlueprintId, It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 1, null, cts.Token);

        // With cancelled token before step execution, the loop breaks immediately
        // and the milestone is marked completed (no step actually failed)
        Assert.True(result.Success);

        // Verify executor was never called
        _mockExecutor.Verify(e => e.ExecuteAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()),
            Times.Never);

        await CleanupBlueprintAsync();
    }

    // --- Tests for ExtractErrorSignature via reflection ---

    [Fact]
    public void ExtractErrorSignature_StandardError_ReturnsCodeAndMessage()
    {
        var sig = InvokeExtractErrorSignature("CS0103: The name 'x' does not exist in the current context\nCS0246: type not found");
        Assert.Equal("CS0103:The name 'x' does not exist in the current context", sig);
    }

    [Fact]
    public void ExtractErrorSignature_NullInput_ReturnsNull()
    {
        var sig = InvokeExtractErrorSignature(null);
        Assert.Null(sig);
    }

    [Fact]
    public void ExtractErrorSignature_WhitespaceInput_ReturnsNull()
    {
        var sig = InvokeExtractErrorSignature("   ");
        Assert.Null(sig);
    }

    [Fact]
    public void ExtractErrorSignature_NoCsCode_FallsBackToFirstLine()
    {
        var sig = InvokeExtractErrorSignature("Build failed for some reason");
        Assert.Equal("Build failed for some reason", sig);
    }

    // --- Tests for ParseBuildResultFromToolOutput via reflection ---

    [Fact]
    public void ParseBuildResultFromToolOutput_ValidNestedResult_ReturnsSuccess()
    {
        var json = "{\"result\": {\"success\": true, \"errors\": [], \"duration_ms\": 150}}";
        var result = InvokeParseBuildResult(json);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Empty(result.Errors);
        Assert.Equal(150, result.DurationMs);
    }

    [Fact]
    public void ParseBuildResultFromToolOutput_FlatResult_ReturnsSuccess()
    {
        var json = "{\"success\": true, \"errors\": [], \"duration_ms\": 200}";
        var result = InvokeParseBuildResult(json);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Equal(200, result.DurationMs);
    }

    [Fact]
    public void ParseBuildResultFromToolOutput_WithErrors_ReturnsFailure()
    {
        var json = @"{""success"": false, ""errors"": [
            {""file_path"": ""src/Foo.cs"", ""line"": 10, ""column"": 5, ""error_code"": ""CS0103"", ""message"": ""name missing"", ""severity"": ""error""}
        ], ""duration_ms"": 100}";
        var result = InvokeParseBuildResult(json);

        Assert.NotNull(result);
        Assert.False(result!.Success);
        Assert.Single(result.Errors);
        Assert.Equal("CS0103", result.Errors[0].ErrorCode);
        Assert.Equal("src/Foo.cs", result.Errors[0].FilePath);
        Assert.Equal(10, result.Errors[0].Line);
        Assert.Equal(5, result.Errors[0].Column);
    }

    [Fact]
    public void ParseBuildResultFromToolOutput_NullInput_ReturnsNull()
    {
        var result = InvokeParseBuildResult(null);
        Assert.Null(result);
    }

    [Fact]
    public void ParseBuildResultFromToolOutput_InvalidJson_ReturnsNull()
    {
        var result = InvokeParseBuildResult("not valid json");
        Assert.Null(result);
    }

    // --- Overlap entropy tests ---

    [Fact]
    public void UnwrapToolResult_ValidNestedResult_ReturnsInnerObject()
    {
        var json = "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":10,\"endLine\":15,\"replacements\":1},\"error\":null}";
        var result = InvokeUnwrapToolResult(json);
        Assert.NotNull(result);
        Assert.True(result!.Value.TryGetProperty("path", out var pathProp));
        Assert.Equal("/tmp/foo.cs", pathProp.GetString());
        Assert.Equal(10, result.Value.GetProperty("startLine").GetInt32());
        Assert.Equal(15, result.Value.GetProperty("endLine").GetInt32());
    }

    [Fact]
    public void UnwrapToolResult_FlatResult_ReturnsAsIs()
    {
        var json = "{\"path\":\"/tmp/foo.cs\",\"startLine\":5,\"endLine\":8,\"replacements\":1}";
        var result = InvokeUnwrapToolResult(json);
        Assert.NotNull(result);
        Assert.Equal("/tmp/foo.cs", result!.Value.GetProperty("path").GetString());
    }

    [Fact]
    public void UnwrapToolResult_NullInput_ReturnsNull()
    {
        Assert.Null(InvokeUnwrapToolResult(null));
    }

    [Fact]
    public void UnwrapToolResult_InvalidJson_ReturnsNull()
    {
        Assert.Null(InvokeUnwrapToolResult("not json"));
    }

    [Fact]
    public void UnwrapToolResult_NullResult_ReturnsNull()
    {
        var json = "{\"result\":null,\"error\":null}";
        Assert.Null(InvokeUnwrapToolResult(json));
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_NonOverlappingEdits_EntropyStaysZero()
    {
        var blueprint = CreateTestBlueprint();
        await WriteBlueprintAsync(blueprint);

        _mockCheckpoint.Setup(c => c.CacheMilestoneStateAsync(testBlueprintId, It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);
        _mockCheckpoint.Setup(c => c.CommitMilestoneAsync(testBlueprintId))
            .Returns(Task.CompletedTask);

        // 4 non-overlapping edits on different line ranges in the same file
        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ReturnsAsync(new AgenticResult(
                "{\"success\": true, \"notes\": \"done\"}",
                1,
                new List<ToolCallResult>
                {
                    new ToolCallResult("call_1", "edit_file", "{\"path\":\"/tmp/foo.cs\",\"oldString\":\"a\",\"newString\":\"b\"}",
                        "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":1,\"endLine\":1,\"replacements\":1},\"error\":null}"),
                    new ToolCallResult("call_2", "edit_file", "{\"path\":\"/tmp/foo.cs\",\"oldString\":\"c\",\"newString\":\"d\"}",
                        "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":10,\"endLine\":10,\"replacements\":1},\"error\":null}"),
                    new ToolCallResult("call_3", "edit_file", "{\"path\":\"/tmp/foo.cs\",\"oldString\":\"e\",\"newString\":\"f\"}",
                        "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":25,\"endLine\":25,\"replacements\":1},\"error\":null}"),
                    new ToolCallResult("call_4", "edit_file", "{\"path\":\"/tmp/foo.cs\",\"oldString\":\"g\",\"newString\":\"h\"}",
                        "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":40,\"endLine\":40,\"replacements\":1},\"error\":null}"),
                    new ToolCallResult("call_5", "run_build", "{}",
                        "{\"success\": true, \"errors\": [], \"warnings\": [], \"duration_ms\": 100}")
                },
                false,
                new List<CompactionSummary>()));

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 1, null);

        Assert.True(result.Success);
        var persisted = await LoadBlueprintAsync();
        Assert.NotNull(persisted);
        Assert.Equal(0, persisted.EditEntropyCounter);
        Assert.Equal(MilestoneStatus.Completed, persisted.Milestones[0].Status);

        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_OverlappingEdits_EntropyIncrements()
    {
        var blueprint = CreateTestBlueprint();
        await WriteBlueprintAsync(blueprint);

        _mockCheckpoint.Setup(c => c.CacheMilestoneStateAsync(testBlueprintId, It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);

        // 4 edits on the same line range (10-15) — all overlap
        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ReturnsAsync(new AgenticResult(
                "{\"success\": false, \"notes\": \"loop\"}",
                1,
                new List<ToolCallResult>
                {
                    new ToolCallResult("call_1", "edit_file", "{\"path\":\"/tmp/foo.cs\",\"oldString\":\"a\",\"newString\":\"b\"}",
                        "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":10,\"endLine\":15,\"replacements\":1},\"error\":null}"),
                    new ToolCallResult("call_2", "edit_file", "{\"path\":\"/tmp/foo.cs\",\"oldString\":\"b\",\"newString\":\"c\"}",
                        "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":10,\"endLine\":15,\"replacements\":1},\"error\":null}"),
                    new ToolCallResult("call_3", "edit_file", "{\"path\":\"/tmp/foo.cs\",\"oldString\":\"c\",\"newString\":\"d\"}",
                        "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":10,\"endLine\":15,\"replacements\":1},\"error\":null}"),
                    new ToolCallResult("call_4", "edit_file", "{\"path\":\"/tmp/foo.cs\",\"oldString\":\"d\",\"newString\":\"e\"}",
                        "{\"result\":{\"path\":\"/tmp/foo.cs\",\"startLine\":10,\"endLine\":15,\"replacements\":1},\"error\":null}"),
                    new ToolCallResult("call_5", "run_build", "{}",
                        "{\"success\": false, \"errors\": [{\"file_path\":\"/tmp/foo.cs\",\"line\":10,\"column\":1,\"error_code\":\"CS0103\",\"message\":\"error\",\"severity\":\"error\"}], \"warnings\": [], \"duration_ms\": 100}")
                },
                false,
                new List<CompactionSummary>()));

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 1, null);

        // 4 edits on same range: edit 1 (no overlap), edit 2 (overlap=1), edit 3 (overlap=2), edit 4 (overlap=3)
        // Entropy = 3 which is NOT > MaxEditEntropy (3), so no hard halt
        // But build fails, so step fails
        Assert.False(result.Success);

        await CleanupBlueprintAsync();
    }

    [Fact]
    public async Task ExecuteMilestoneAsync_WriteFile_NoEntropyIncrement()
    {
        var blueprint = CreateTestBlueprint();
        await WriteBlueprintAsync(blueprint);

        _mockCheckpoint.Setup(c => c.CacheMilestoneStateAsync(testBlueprintId, It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);
        _mockCheckpoint.Setup(c => c.CommitMilestoneAsync(testBlueprintId))
            .Returns(Task.CompletedTask);

        // write_file should not increment entropy
        _mockExecutor.Setup(e => e.ExecuteAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<Dictionary<string, Func<string, CancellationToken, Task<string>>>>(), It.IsAny<List<LLMMessage>>()))
            .ReturnsAsync(new AgenticResult(
                "{\"success\": true, \"notes\": \"done\"}",
                1,
                new List<ToolCallResult>
                {
                    new ToolCallResult("call_1", "write_file", "{\"path\":\"/tmp/new.cs\",\"content\":\"...\"}",
                        "{\"result\":{\"path\":\"/tmp/new.cs\",\"existed\":false},\"error\":null}"),
                    new ToolCallResult("call_2", "write_file", "{\"path\":\"/tmp/other.cs\",\"content\":\"...\"}",
                        "{\"result\":{\"path\":\"/tmp/other.cs\",\"existed\":true},\"error\":null}"),
                    new ToolCallResult("call_3", "run_build", "{}",
                        "{\"success\": true, \"errors\": [], \"warnings\": [], \"duration_ms\": 100}")
                },
                false,
                new List<CompactionSummary>()));

        var handler = CreateHandler();
        var result = await handler.ExecuteMilestoneAsync(testBlueprintId, 1, null);

        Assert.True(result.Success);
        var persisted = await LoadBlueprintAsync();
        Assert.NotNull(persisted);
        Assert.Equal(0, persisted.EditEntropyCounter);

        await CleanupBlueprintAsync();
    }

    // --- Reflection helpers for private methods ---

    static string? InvokeExtractErrorSignature(string? errorText)
    {
        var method = typeof(ArtificerHandler).GetMethod("ExtractErrorSignature",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        return (string?)method!.Invoke(null, new object?[] { errorText });
    }

    static BuildResult? InvokeParseBuildResult(string? json)
    {
        var mockExecutor = new Mock<AgenticExecutor>(
            Mock.Of<ILLMClient>(),
            Mock.Of<IMcpService>(),
            Mock.Of<ILogger<AgenticExecutor>>(),
            default(IContextPruner?),
            default(IContextCompactor?),
            default(ISessionRepository?),
            default(IOptions<SelectivePrunerOptions>?));
        var planDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(planDir);
        var planManager = new MarkdownPlanManager(Mock.Of<ILogger<MarkdownPlanManager>>(), planDir);
        var focusChain = new FocusChainEngine(Mock.Of<ILogger<FocusChainEngine>>(), planManager);
        var handler = Activator.CreateInstance(typeof(ArtificerHandler),
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
            null,
            new object[] {
                mockExecutor.Object,
                Mock.Of<ISlotStateManager>(),
                Mock.Of<ISessionStateTracker>(),
                focusChain,
                Mock.Of<IObserverHandler>(),
                planManager,
                Mock.Of<IHubContext<ChatHub>>(),
                Mock.Of<ILogger<ArtificerHandler>>(),
                SharedMocks.CreateConfiguration(),
                Mock.Of<IToolRegistryService>(),
                Mock.Of<IExecutionArchiver>()
            },
            null);

        var method = typeof(ArtificerHandler).GetMethod("ParseBuildResultFromToolOutput",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        return (BuildResult?)method!.Invoke(handler, new object?[] { json });
    }

    static System.Text.Json.JsonElement? InvokeUnwrapToolResult(string? json)
    {
        var method = typeof(ArtificerHandler).GetMethod("UnwrapToolResult",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        return (System.Text.Json.JsonElement?)method!.Invoke(null, new object?[] { json });
    }

    async Task<ActiveBlueprintState?> LoadBlueprintAsync()
    {
        if (!_planManager.HasActivePlan()) return null;
        var metadata = await _planManager.ReadMetadataAsync();
        if (metadata == null) return null;
        var milestones = await _planManager.ReadPlanAsync();

        return new ActiveBlueprintState
        {
            BlueprintId = metadata.BlueprintId,
            MasterObjective = metadata.MasterObjective,
            TargetProject = metadata.TargetProject,
            FileScopes = milestones.SelectMany(m => m.Steps.SelectMany(s => s.TargetFilePaths)).Distinct().ToList(),
            Milestones = milestones,
            IsGrounded = metadata.IsGrounded,
            EditEntropyCounter = metadata.EditEntropyCounter,
            SameErrorRecursionCount = metadata.SameErrorRecursionCount,
            LastCompilerErrorMessage = metadata.LastCompilerErrorMessage,
            RequiresHumanIntervention = metadata.RequiresHumanIntervention,
            DirtyFiles = metadata.DirtyFiles,
            LastModifiedFilePath = metadata.LastModifiedFilePath,
            IdentifiedBlockers = metadata.IdentifiedBlockers,
            PreFlightFrictionNotes = new List<string>(),
            ObserverSuggestedAdjustments = new List<string>()
        };
    }
}

// Serialize tests that share plan files (TODO.md + execution_metadata.json)
[CollectionDefinition("ArtificerHandlerCollection")]
public class ArtificerHandlerCollectionDefinition { }
