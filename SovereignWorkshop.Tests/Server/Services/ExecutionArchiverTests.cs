using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Services;
using SovereignWorkshop.Server.Services.Agentic;
using Xunit;

namespace SovereignWorkshop.Tests.Server.Services;

public class ExecutionArchiverTests
{
    readonly Mock<ILibrarianClient> _mockLibrarian;
    readonly Mock<IHubContext<ChatHub>> _mockHub;
    readonly IConfiguration _config;

    public ExecutionArchiverTests()
    {
        _mockLibrarian = new Mock<ILibrarianClient>(MockBehavior.Loose);
        _mockLibrarian.Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.Accepted));

        _mockHub = new Mock<IHubContext<ChatHub>>(MockBehavior.Loose);
        _config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "ExecutionArchiver:CollectionName", "test_collection" }
            })
            .Build();
    }

    ExecutionArchiver CreateArchiver() => new ExecutionArchiver(
        _mockLibrarian.Object,
        _mockHub.Object,
        NullLogger<ExecutionArchiver>.Instance,
        _config);

    ActiveBlueprintState CreateBlueprint(
        List<StateMilestone>? milestones = null,
        bool isGrounded = true)
    {
        return new ActiveBlueprintState
        {
            BlueprintId = Guid.NewGuid(),
            MasterObjective = "Test refactoring",
            TargetProject = "TestProject",
            FileScopes = new List<string> { "src/Foo.cs" },
            IsGrounded = isGrounded,
            PreFlightFrictionNotes = new List<string> { "Note 1" },
            ObserverSuggestedAdjustments = new List<string> { "Adjustment 1" },
            Milestones = milestones ?? new List<StateMilestone>
            {
                new StateMilestone
                {
                    Order = 1,
                    Description = "Refactor Foo",
                    Status = MilestoneStatus.Completed,
                    ExecutionNotes = "All steps completed successfully",
                    Steps = new List<TechnicalStep>
                    {
                        new TechnicalStep
                        {
                            StepOrder = 1,
                            Description = "Create class",
                            Status = StepStatus.Completed,
                            TargetFilePaths = new List<string> { "src/Foo.cs" },
                            VerificationConstraint = "Build succeeds"
                        }
                    }
                }
            },
            CurrentStepNotes = "Execution completed",
            IdentifiedBlockers = new List<ActiveBlocker>()
        };
    }

    [Fact]
    public async Task ArchiveExecutionAsync_Success_ReturnsArchivalResult()
    {
        var blueprint = CreateBlueprint();
        var archiver = CreateArchiver();

        var result = await archiver.ArchiveExecutionAsync(blueprint);

        Assert.True(result.Success);
        Assert.Contains("Test refactoring", result.BookTitle);
        Assert.True(result.SectionsArchived > 0);
        Assert.Null(result.Error);

        _mockLibrarian.Verify(l => l.IntakeAsync(
            It.Is<IntakeRequest>(r =>
                r.SummaryCandidate != null &&
                r.SummaryCandidate.Contains("Test refactoring") &&
                r.CollectionName == "test_collection"),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ArchiveExecutionAsync_LibrarianFailure_ReturnsError()
    {
        _mockLibrarian.Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var blueprint = CreateBlueprint();
        var archiver = CreateArchiver();

        var result = await archiver.ArchiveExecutionAsync(blueprint);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Contains("500", result.Error);
    }

    [Fact]
    public async Task ArchiveExecutionAsync_WithFailedMilestones_IncludesInBook()
    {
        var blueprint = CreateBlueprint(milestones: new List<StateMilestone>
        {
            new StateMilestone
            {
                Order = 1,
                Description = "Completed milestone",
                Status = MilestoneStatus.Completed,
                Steps = new List<TechnicalStep>
                {
                    new TechnicalStep
                    {
                        StepOrder = 1,
                        Description = "Step 1",
                        Status = StepStatus.Completed,
                        TargetFilePaths = new List<string> { "src/A.cs" }
                    }
                }
            },
            new StateMilestone
            {
                Order = 2,
                Description = "Failed milestone",
                Status = MilestoneStatus.Failed,
                Steps = new List<TechnicalStep>()
            }
        });

        var archiver = CreateArchiver();
        var result = await archiver.ArchiveExecutionAsync(blueprint);

        Assert.True(result.Success);

        // Verify the intake was called with content mentioning both milestones
        _mockLibrarian.Verify(l => l.IntakeAsync(
            It.Is<IntakeRequest>(r =>
                r.SummaryCandidate!.Contains("Completed milestone") &&
                r.SummaryCandidate.Contains("Failed milestone")),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ArchiveExecutionAsync_WithBlockers_IncludesBlockersPart()
    {
        var blueprint = CreateBlueprint();
        blueprint.IdentifiedBlockers.Add(new ActiveBlocker
        {
            Code = "TEST_BLOCKER",
            Description = "Test blocker description",
            Timestamp = new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc)
        });

        var archiver = CreateArchiver();
        var result = await archiver.ArchiveExecutionAsync(blueprint);

        Assert.True(result.Success);

        _mockLibrarian.Verify(l => l.IntakeAsync(
            It.Is<IntakeRequest>(r =>
                r.SummaryCandidate!.Contains("TEST_BLOCKER") &&
                r.SummaryCandidate.Contains("Test blocker description")),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ArchiveExecutionAsync_NullBlueprint_ThrowsArgumentNullException()
    {
        var archiver = CreateArchiver();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            archiver.ArchiveExecutionAsync(null!));
    }

    [Fact]
    public async Task ArchiveExecutionAsync_EmptyMilestones_CreatesMinimalBook()
    {
        var blueprint = CreateBlueprint(milestones: new List<StateMilestone>());

        var archiver = CreateArchiver();
        var result = await archiver.ArchiveExecutionAsync(blueprint);

        Assert.True(result.Success);
        Assert.Contains("Test refactoring", result.BookTitle);
    }

    [Fact]
    public async Task ArchiveExecutionAsync_LibrarianException_ReturnsFailure()
    {
        _mockLibrarian.Setup(l => l.IntakeAsync(It.IsAny<IntakeRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Network error"));

        var blueprint = CreateBlueprint();
        var archiver = CreateArchiver();

        var result = await archiver.ArchiveExecutionAsync(blueprint);

        Assert.False(result.Success);
        Assert.Contains("Network error", result.Error);
    }
}
