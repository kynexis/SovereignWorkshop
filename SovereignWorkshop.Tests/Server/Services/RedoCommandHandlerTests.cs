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

public class RedoCommandHandlerTests
{
    readonly Mock<IArtificerHandler> _artificerMock;
    readonly ListLogger<RedoCommandHandler> _logger;

    public RedoCommandHandlerTests()
    {
        _artificerMock = new Mock<IArtificerHandler>();
        _logger = new ListLogger<RedoCommandHandler>();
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
    public async Task ExecuteAsync_CallsRedoMilestoneAsync()
    {
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test objective",
            IsGrounded = true,
            Milestones = new List<StateMilestone>()
        };

        _artificerMock.Setup(a => a.RedoMilestoneAsync(blueprint.BlueprintId, "test-session", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = CreateHandler();
        var context = new CommandContext
        {
            Blueprint = blueprint,
            SessionId = "test-session"
        };

        var result = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("re-applied", result.Output);
        _artificerMock.Verify(a => a.RedoMilestoneAsync(blueprint.BlueprintId, "test-session", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_PassesBlueprintId()
    {
        var blueprintId = Guid.NewGuid();
        var blueprint = new ActiveBlueprintState
        {
            BlueprintId = blueprintId,
            MasterObjective = "Test objective",
            IsGrounded = true,
            Milestones = new List<StateMilestone>()
        };

        _artificerMock.Setup(a => a.RedoMilestoneAsync(blueprintId, "session-123", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = CreateHandler();
        var context = new CommandContext
        {
            Blueprint = blueprint,
            SessionId = "session-123"
        };

        await handler.ExecuteAsync(context, CancellationToken.None);

        _artificerMock.Verify(a => a.RedoMilestoneAsync(blueprintId, "session-123", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void Name_IsSlashRedo()
    {
        var handler = CreateHandler();
        Assert.Equal("/redo", handler.Name);
    }

    [Fact]
    public void Description_IsNotEmpty()
    {
        var handler = CreateHandler();
        Assert.NotEmpty(handler.Description);
    }

    RedoCommandHandler CreateHandler()
    {
        return new RedoCommandHandler(_artificerMock.Object, _logger);
    }
}
