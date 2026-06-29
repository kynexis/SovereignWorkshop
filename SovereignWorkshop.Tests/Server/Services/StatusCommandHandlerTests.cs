using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services.Terminal.Commands;
using SovereignWorkshop.Tests.Fakes;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class StatusCommandHandlerTests
{
    readonly ListLogger<StatusCommandHandler> _logger;

    public StatusCommandHandlerTests()
    {
        _logger = new ListLogger<StatusCommandHandler>();
    }

    [Fact]
    public async Task ExecuteAsync_NoBlueprint_ReturnsFailure()
    {
        var handler = CreateHandler();
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result!.Success);
        Assert.Equal("No active blueprint found.", result.Error);
    }

    [Fact]
    public async Task ExecuteAsync_EmptyMilestones_ShowsNone()
    {
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test objective",
            IsGrounded = true,
            Milestones = new List<StateMilestone>()
        };

        var handler = CreateHandler();
        var context = new CommandContext { Blueprint = blueprint };
        var result = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("(none)", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_MixedStatuses_ShowsAllMarkers()
    {
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test objective",
            IsGrounded = true,
            Milestones = new List<StateMilestone>
            {
                new() { Order = 1, Description = "Completed milestone", Status = MilestoneStatus.Completed, Steps = new List<TechnicalStep>() },
                new() { Order = 2, Description = "Active milestone", Status = MilestoneStatus.Active, Steps = new List<TechnicalStep>() },
                new() { Order = 3, Description = "Failed milestone", Status = MilestoneStatus.Failed, Steps = new List<TechnicalStep>() },
                new() { Order = 4, Description = "Pending milestone", Status = MilestoneStatus.Pending, Steps = new List<TechnicalStep>() }
            }
        };

        var handler = CreateHandler();
        var context = new CommandContext { Blueprint = blueprint };
        var result = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("[1]", result.Output);
        Assert.Contains("[2]", result.Output);
        Assert.Contains("[3]", result.Output);
        Assert.Contains("[4]", result.Output);
        Assert.Contains("1", result.Output);
        Assert.Contains("0", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_WithSteps_ShowsStepCount()
    {
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test objective",
            IsGrounded = false,
            Milestones = new List<StateMilestone>
            {
                new() { Order = 1, Description = "Has steps", Status = MilestoneStatus.Active, Steps = new List<TechnicalStep> { new(), new(), new() } }
            }
        };

        var handler = CreateHandler();
        var context = new CommandContext { Blueprint = blueprint };
        var result = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("(3 steps)", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_WithBlockers_ShowsBlockerCount()
    {
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test objective",
            IsGrounded = true,
            Milestones = new List<StateMilestone>(),
            IdentifiedBlockers = new List<ActiveBlocker>
            {
                new() { Code = "BLOCKER1", Description = "Some blocker" },
                new() { Code = "BLOCKER2", Description = "Another blocker" }
            }
        };

        var handler = CreateHandler();
        var context = new CommandContext { Blueprint = blueprint };
        var result = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("Blockers:", result.Output);
        Assert.Contains("2", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_WithDirtyFiles_ShowsDirtyCount()
    {
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test objective",
            IsGrounded = true,
            Milestones = new List<StateMilestone>(),
            DirtyFiles = new HashSet<string> { "file1.cs", "file2.cs" }
        };

        var handler = CreateHandler();
        var context = new CommandContext { Blueprint = blueprint };
        var result = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("Dirty files:", result.Output);
        Assert.Contains("2", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_LongObjective_Truncates()
    {
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "This is a very long objective that should be truncated in the output because it exceeds the maximum width",
            IsGrounded = true,
            Milestones = new List<StateMilestone>()
        };

        var handler = CreateHandler();
        var context = new CommandContext { Blueprint = blueprint };
        var result = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("...", result.Output);
    }

    [Fact]
    public void Name_IsSlashStatus()
    {
        var handler = CreateHandler();
        Assert.Equal("/status", handler.Name);
    }

    StatusCommandHandler CreateHandler()
    {
        return new StatusCommandHandler(_logger);
    }
}
