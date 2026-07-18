using System.Text.Json;
using SovereignWorkshop.Core.Clients;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Server.Hubs;

namespace SovereignWorkshop.Server.Services.Agentic;

public class ExecutionArchiver : IExecutionArchiver
{
    readonly ILibrarianClient? _librarianClient;
    readonly IHubContext<ChatHub> _hub;
    readonly ILogger<ExecutionArchiver> _logger;
    readonly string _collectionName;

    public ExecutionArchiver(
        ILibrarianClient? librarianClient,
        IHubContext<ChatHub> hub,
        ILogger<ExecutionArchiver> logger,
        IConfiguration config)
    {
        _librarianClient = librarianClient;
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _collectionName = config.GetValue<string>("ExecutionArchiver:CollectionName")
            ?? "warm_knowledge_base";
    }

    public async Task<ArchivalResult> ArchiveExecutionAsync(
        ActiveBlueprintState blueprint,
        CancellationToken ct = default)
    {
        if (blueprint == null) throw new ArgumentNullException(nameof(blueprint));
        if (_librarianClient == null)
        {
            _logger.LogWarning("ExecutionArchiver: RAG is disabled — cannot archive execution for blueprint {BlueprintId}.", blueprint.BlueprintId);
            return new ArchivalResult
            {
                Success = false,
                Error = "RAG is disabled",
                BookTitle = blueprint.MasterObjective,
                SectionsArchived = 0
            };
        }

        _logger.LogInformation("ExecutionArchiver: archiving execution for blueprint {BlueprintId}: {Objective}",
            blueprint.BlueprintId, blueprint.MasterObjective);

        var book = BuildGenesisBook(blueprint);
        var bookTitle = book.BookTitle;
        var sectionsCount = book.Parts.Sum(p => p.Sections.Count);

        try
        {
            var json = JsonSerializer.Serialize(book, new JsonSerializerOptions { WriteIndented = true });
            var intakeRequest = new IntakeRequest
            {
                SummaryCandidate = json,
                CollectionName = _collectionName
            };

            var response = await _librarianClient.IntakeAsync(intakeRequest, ct).ConfigureAwait(false);

            var result = new ArchivalResult
            {
                Success = response.IsSuccessStatusCode,
                BookTitle = bookTitle,
                SectionsArchived = sectionsCount,
                LibrarianResponse = response.IsSuccessStatusCode
                    ? $"Accepted (HTTP {(int)response.StatusCode})"
                    : $"Failed (HTTP {(int)response.StatusCode})"
            };

            if (!response.IsSuccessStatusCode)
            {
                result.Error = $"Librarian intake failed: HTTP {(int)response.StatusCode}";
                _logger.LogWarning("ExecutionArchiver: Librarian intake failed for {BlueprintId}: {Status}",
                    blueprint.BlueprintId, (int)response.StatusCode);
            }
            else
            {
                _logger.LogInformation("ExecutionArchiver: archived {SectionsCount} sections for {BlueprintId}",
                    sectionsCount, blueprint.BlueprintId);
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ExecutionArchiver: failed to archive execution for {BlueprintId}", blueprint.BlueprintId);
            return new ArchivalResult
            {
                Success = false,
                Error = ex.Message,
                BookTitle = bookTitle,
                SectionsArchived = 0
            };
        }
    }

    GenesisBookDto BuildGenesisBook(ActiveBlueprintState blueprint)
    {
        var completedMilestones = blueprint.Milestones
            .Where(m => m.Status == MilestoneStatus.Completed)
            .ToList();

        var failedMilestones = blueprint.Milestones
            .Where(m => m.Status == MilestoneStatus.Failed)
            .ToList();

        var book = new GenesisBookDto
        {
            BookTitle = $"Execution: {blueprint.MasterObjective}",
            BookPreamble = BuildPreamble(blueprint, completedMilestones, failedMilestones),
            Parts = new List<GenesisPartDto>()
        };

        // Part 1: Execution Summary
        book.Parts.Add(new GenesisPartDto
        {
            PartTitle = "Execution Summary",
            PartPreamble = $"Blueprint {blueprint.BlueprintId:N} executed against project {blueprint.TargetProject}.",
            Sections = new List<GenesisSectionDto>
            {
                new GenesisSectionDto
                {
                    Title = "Outcome",
                    Artifact = $"Completed: {completedMilestones.Count}/{blueprint.Milestones.Count} milestones. " +
                        $"Failed: {failedMilestones.Count}. " +
                        $"RequiresIntervention: {blueprint.RequiresHumanIntervention}.",
                    Revelation = blueprint.CurrentStepNotes
                }
            }
        });

        // Part 2: Pre-Flight Analysis
        if (blueprint.PreFlightFrictionNotes.Count > 0 || blueprint.ObserverSuggestedAdjustments.Count > 0)
        {
            book.Parts.Add(new GenesisPartDto
            {
                PartTitle = "Pre-Flight Analysis",
                Sections = new List<GenesisSectionDto>
                {
                    new GenesisSectionDto
                    {
                        Title = "Friction Points",
                        Artifact = string.Join("; ", blueprint.PreFlightFrictionNotes),
                        Revelation = string.Join("; ", blueprint.ObserverSuggestedAdjustments)
                    }
                }
            });
        }

        // Part 3: Technical Changes (per completed milestone)
        if (completedMilestones.Count > 0)
        {
            var techPart = new GenesisPartDto
            {
                PartTitle = "Technical Changes",
                Sections = new List<GenesisSectionDto>()
            };

            foreach (var milestone in completedMilestones)
            {
                var modifiedFiles = milestone.Steps
                    .SelectMany(s => s.TargetFilePaths)
                    .Distinct()
                    .ToList();

                var completedSteps = milestone.Steps
                    .Where(s => s.Status == StepStatus.Completed)
                    .ToList();

                var section = new GenesisSectionDto
                {
                    Title = $"Milestone {milestone.Order}: {milestone.Description}",
                    Artifact = BuildMilestoneArtifact(milestone, completedSteps, modifiedFiles),
                    Revelation = milestone.ExecutionNotes
                };

                techPart.Sections.Add(section);
            }

            book.Parts.Add(techPart);
        }

        // Part 4: Blockers and Lessons Learned
        if (blueprint.IdentifiedBlockers.Count > 0)
        {
            book.Parts.Add(new GenesisPartDto
            {
                PartTitle = "Blockers and Lessons",
                Sections = blueprint.IdentifiedBlockers.Select(b => new GenesisSectionDto
                {
                    Title = $"Blocker: {b.Code}",
                    Artifact = $"Timestamp: {b.Timestamp:u}",
                    Revelation = b.Description
                }).ToList()
            });
        }

        return book;
    }

    string BuildPreamble(ActiveBlueprintState blueprint, List<StateMilestone> completed, List<StateMilestone> failed)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Master objective: {blueprint.MasterObjective}");
        sb.AppendLine($"Target project: {blueprint.TargetProject}");
        sb.AppendLine($"File scopes: {string.Join(", ", blueprint.FileScopes)}");
        sb.AppendLine($"Is grounded: {blueprint.IsGrounded}");
        sb.AppendLine($"Completed milestones: {completed.Count}/{blueprint.Milestones.Count}");

        if (failed.Count > 0)
        {
            sb.AppendLine($"Failed milestones: {string.Join(", ", failed.Select(m => m.Order))}");
        }

        if (blueprint.PreFlightFrictionNotes.Count > 0)
        {
            sb.AppendLine($"Pre-flight friction notes: {blueprint.PreFlightFrictionNotes.Count}");
        }

        if (blueprint.IdentifiedBlockers.Count > 0)
        {
            sb.AppendLine($"Identified blockers: {blueprint.IdentifiedBlockers.Count}");
        }

        return sb.ToString().Trim();
    }

    string BuildMilestoneArtifact(StateMilestone milestone, List<TechnicalStep> completedSteps, List<string> modifiedFiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Steps completed: {completedSteps.Count}/{milestone.Steps.Count}");
        sb.AppendLine($"Target files: {string.Join(", ", modifiedFiles)}");

        foreach (var step in completedSteps)
        {
            sb.AppendLine($"  Step {step.StepOrder}: {step.Description}");
            if (!string.IsNullOrEmpty(step.VerificationConstraint))
            {
                sb.AppendLine($"    Verification: {step.VerificationConstraint}");
            }
        }

        return sb.ToString().Trim();
    }
}
