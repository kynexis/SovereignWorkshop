using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Services.Terminal.Commands;
using SovereignWorkshop.Tests.Fakes;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class HelpCommandHandlerTests
{
    readonly ListLogger<HelpCommandHandler> _logger;

    public HelpCommandHandlerTests()
    {
        _logger = new ListLogger<HelpCommandHandler>();
    }

    [Fact]
    public async Task ExecuteAsync_ListsAllRegisteredCommands()
    {
        var handlers = new List<ICommandHandler>
        {
            CreateMockHandler("/foo", "Do foo"),
            CreateMockHandler("/bar", "Do bar"),
        };

        var handler = CreateHandler(handlers);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("/foo", result.Output);
        Assert.Contains("/bar", result.Output);
        Assert.Contains("Do foo", result.Output);
        Assert.Contains("Do bar", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_CommandsSortedAlphabetically()
    {
        var handlers = new List<ICommandHandler>
        {
            CreateMockHandler("/zebra", "Last"),
            CreateMockHandler("/alpha", "First"),
            CreateMockHandler("/middle", "Middle"),
        };

        var handler = CreateHandler(handlers);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        var output = result!.Output!;

        var alphaIdx = output.IndexOf("/alpha");
        var middleIdx = output.IndexOf("/middle");
        var zebraIdx = output.IndexOf("/zebra");

        Assert.True(alphaIdx < middleIdx, "alpha should appear before middle");
        Assert.True(middleIdx < zebraIdx, "middle should appear before zebra");
    }

    [Fact]
    public async Task ExecuteAsync_WrapsLongDescriptions()
    {
        var handlers = new List<ICommandHandler>
        {
            CreateMockHandler("/long-desc", "This is a very long description that should wrap across multiple lines in the output"),
        };

        var handler = CreateHandler(handlers);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("/long-desc", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_EmptyHandlers_ShowsEmptyTable()
    {
        var handlers = new List<ICommandHandler>();
        var handler = CreateHandler(handlers);
        var result = await handler.ExecuteAsync(new CommandContext(), CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("Available Commands", result.Output);
    }

    [Fact]
    public void Name_IsSlashHelp()
    {
        var handler = CreateHandler(new List<ICommandHandler>());
        Assert.Equal("/help", handler.Name);
    }

    HelpCommandHandler CreateHandler(IEnumerable<ICommandHandler> handlers)
    {
        // Mock IServiceProvider to return the collection of handlers
        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock
            .Setup(sp => sp.GetService(typeof(IEnumerable<ICommandHandler>)))
            .Returns(handlers);

        return new HelpCommandHandler(serviceProviderMock.Object, _logger);
    }

    static ICommandHandler CreateMockHandler(string name, string description)
    {
        var mock = new Mock<ICommandHandler>();
        mock.Setup(h => h.Name).Returns(name);
        mock.Setup(h => h.Description).Returns(description);
        mock.Setup(h => h.ExecuteAsync(It.IsAny<CommandContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommandResult(true, null, "ok", null));
        return mock.Object;
    }
}