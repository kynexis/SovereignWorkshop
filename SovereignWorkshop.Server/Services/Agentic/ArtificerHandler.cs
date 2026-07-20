using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Services.MCP;
using SovereignWorkshop.Utils;

namespace SovereignWorkshop.Server.Services.Agentic;

public class ArtificerHandler : IArtificerHandler
{
    readonly AgenticExecutor _agenticExecutor;
    readonly ISlotStateManager _slotStateManager;
    readonly ISessionStateTracker _checkpointManager;
    readonly FocusChainEngine _focusChainEngine;
    readonly IObserverHandler _observerHandler;
    readonly IExecutionArchiver? _executionArchiver;
    readonly MarkdownPlanManager _planManager;
    readonly IHubContext<ChatHub> _hub;
    readonly ILogger<ArtificerHandler> _logger;
    readonly string _snapshotDir;
    readonly string _workspaceRoot;
    readonly string _workspaceContext;
    readonly string _agenticInstructions;
    readonly string _artificerPrompt;
    readonly IToolRegistryService _toolRegistry;
    readonly bool _autoArchiveOnSuccess;

    const int ArtificerSlotId = 1;
    const int MaxBuildRetries = 3;
    const int MaxEditEntropy = 3;
    const int MaxErrorRecursion = 3;

    readonly record struct EditRegion(string FilePath, int StartLine, int EndLine);

    // For stripping file paths, line numbers, and columns from compiler errors for recursion comparison
    static readonly Regex ErrorSignatureRegex = new(
        @"^[^:]+:\d+:\d+:\s*",
        RegexOptions.Compiled);

    public ArtificerHandler(
        AgenticExecutor agenticExecutor,
        ISlotStateManager slotStateManager,
        ISessionStateTracker checkpointManager,
        FocusChainEngine focusChainEngine,
        IObserverHandler observerHandler,
        MarkdownPlanManager planManager,
        IHubContext<ChatHub> hub,
        ILogger<ArtificerHandler> logger,
        IConfiguration config,
        IToolRegistryService toolRegistry,
        IExecutionArchiver? executionArchiver = null)
    {
        _agenticExecutor = agenticExecutor ?? throw new ArgumentNullException(nameof(agenticExecutor));
        _slotStateManager = slotStateManager ?? throw new ArgumentNullException(nameof(slotStateManager));
        _checkpointManager = checkpointManager ?? throw new ArgumentNullException(nameof(checkpointManager));
        _focusChainEngine = focusChainEngine ?? throw new ArgumentNullException(nameof(focusChainEngine));
        _observerHandler = observerHandler ?? throw new ArgumentNullException(nameof(observerHandler));
        _executionArchiver = executionArchiver;
        _planManager = planManager ?? throw new ArgumentNullException(nameof(planManager));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _snapshotDir = config.GetValue<string>("LlamaServer:Local:SlotSavePath")
            ?? Path.Combine(Directory.GetCurrentDirectory(), "slot-snapshots");
        _workspaceRoot = config["WorkspaceRoot"] ?? Environment.CurrentDirectory;
        _workspaceContext = WorkspaceContextLoader.LoadAgentsMd(_workspaceRoot);
        _agenticInstructions = WorkspaceContextLoader.LoadAgenticInstructions(_workspaceRoot);
        _artificerPrompt = LoadArtificerPrompt(_workspaceRoot);
        _toolRegistry = toolRegistry;
        _autoArchiveOnSuccess = config.GetValue<bool?>("ExecutionArchiver:AutoArchiveOnSuccess")
            ?? true;
    }

    string WithWorkspaceContext(string rolePrompt, IEnumerable<string>? categories = null)
    {
        var toolsXml = categories != null && categories.Any()
            ? _toolRegistry.GetToolDefinitionsForHermesPrompt(categories)
            : string.Empty;
        return WorkspaceContextLoader.ComposeSystemPrompt(
            rolePrompt, _workspaceRoot, _workspaceContext, toolsXml, _agenticInstructions);
    }

    public async Task<ExecutionResult> ExecuteMilestoneAsync(
        Guid blueprintId,
        int milestoneOrder,
        string? sessionId,
        CancellationToken ct = default)
    {
        var blueprint = await LoadBlueprintAsync(blueprintId).ConfigureAwait(false);
        if (blueprint == null)
        {
            return new ExecutionResult(false, "Blueprint not found", null, 0, 0);
        }

        if (blueprint.RequiresHumanIntervention)
        {
            return new ExecutionResult(false, "Blueprint requires human intervention", blueprint, 0, blueprint.Milestones.Count);
        }

        var milestone = blueprint.Milestones.FirstOrDefault(m => m.Order == milestoneOrder);
        if (milestone == null)
        {
            return new ExecutionResult(false, $"Milestone {milestoneOrder} not found", blueprint, 0, blueprint.Milestones.Count);
        }

        if (milestone.Status == MilestoneStatus.Completed)
        {
            _logger.LogDebug("ArtificerHandler: milestone {Order} already completed, skipping", milestoneOrder);
            return new ExecutionResult(true, null, blueprint, 1, blueprint.Milestones.Count);
        }

        // Set milestone active
        milestone.Status = MilestoneStatus.Active;
        await WriteBlueprintAsync(blueprint).ConfigureAwait(false);
        await BroadcastEvent(sessionId, "MilestoneStarted", new
        {
            blueprintId,
            milestoneOrder,
            milestoneDescription = milestone.Description,
            stepCount = milestone.Steps.Count
        }).ConfigureAwait(false);

        // Cache baseline state before edits
        var allTargetFiles = milestone.Steps
            .SelectMany(s => s.TargetFilePaths)
            .Distinct()
            .ToList();

        if (allTargetFiles.Any())
        {
            await _checkpointManager.CacheMilestoneStateAsync(blueprintId, allTargetFiles).ConfigureAwait(false);
        }

        // Execute each technical step
        bool milestoneSuccess = true;
        foreach (var step in milestone.Steps)
        {
            if (ct.IsCancellationRequested) break;

            var stepResult = await ExecuteStepAsync(blueprint, milestone, step, sessionId, ct).ConfigureAwait(false);

            if (!stepResult)
            {
                milestoneSuccess = false;
                milestone.Status = MilestoneStatus.Failed;
                await WriteBlueprintAsync(blueprint).ConfigureAwait(false);
                break;
            }
        }

        if (milestoneSuccess && milestone.Status != MilestoneStatus.Failed)
        {
            milestone.Status = MilestoneStatus.Completed;
            blueprint.EditEntropyCounter = 0;
            blueprint.SameErrorRecursionCount = 0;
            blueprint.LastCompilerErrorMessage = null;

            // Commit checkpoint on success
            await _checkpointManager.CommitMilestoneAsync(blueprintId).ConfigureAwait(false);
            await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

            await BroadcastEvent(sessionId, "MilestoneCompleted", new
            {
                blueprintId,
                milestoneOrder,
                milestoneDescription = milestone.Description
            }).ConfigureAwait(false);
        }

        return new ExecutionResult(
            milestoneSuccess,
            milestoneSuccess ? null : "Milestone execution failed",
            blueprint,
            milestoneSuccess ? 1 : 0,
            blueprint.Milestones.Count);
    }

    public async Task<ExecutionResult> ExecuteFullBlueprintAsync(
        Guid blueprintId,
        string? sessionId,
        CancellationToken ct = default)
    {
        var blueprint = await LoadBlueprintAsync(blueprintId).ConfigureAwait(false);
        if (blueprint == null)
        {
            return new ExecutionResult(false, "Blueprint not found", null, 0, 0);
        }

        if (!blueprint.IsGrounded)
        {
            return new ExecutionResult(false, "Blueprint is not grounded. Run pre-flight grounding first.", blueprint, 0, blueprint.Milestones.Count);
        }

        if (blueprint.RequiresHumanIntervention)
        {
            return new ExecutionResult(false, "Blueprint requires human intervention", blueprint, 0, blueprint.Milestones.Count);
        }

        await BroadcastEvent(sessionId, "ExecutionStarted", new
        {
            blueprintId,
            masterObjective = blueprint.MasterObjective,
            milestoneCount = blueprint.Milestones.Count
        }).ConfigureAwait(false);

        int completedCount = 0;

        foreach (var milestone in blueprint.Milestones.OrderBy(m => m.Order))
        {
            if (ct.IsCancellationRequested) break;
            if (milestone.Status == MilestoneStatus.Completed)
            {
                completedCount++;
                continue;
            }

            // Reset safety counters for each milestone
            blueprint.EditEntropyCounter = 0;
            blueprint.SameErrorRecursionCount = 0;
            blueprint.LastCompilerErrorMessage = null;

            var result = await ExecuteMilestoneAsync(blueprintId, milestone.Order, sessionId, ct).ConfigureAwait(false);

            if (!result.Success)
            {
                await BroadcastEvent(sessionId, "ExecutionFailed", new
                {
                    blueprintId,
                    milestoneOrder = milestone.Order,
                    error = result.Error,
                    completedMilestones = completedCount,
                    totalMilestones = blueprint.Milestones.Count
                }).ConfigureAwait(false);

                return new ExecutionResult(
                    false,
                    result.Error,
                    result.FinalState ?? blueprint,
                    completedCount,
                    blueprint.Milestones.Count);
            }

            completedCount++;
        }

        // Post-execution holistic review by Observer
        var reviewResult = await RunPostExecutionReviewAsync(blueprint, sessionId, ct).ConfigureAwait(false);

        if (!reviewResult.Approved && reviewResult.StrictReject)
        {
            _logger.LogWarning("Observer strictly rejected execution: {Feedback}", reviewResult.Feedback);

            // Single fix retry
            var fixPrompt = $@"The Observer reviewed the completed execution and found blocking issues:

{reviewResult.Feedback}

Suggested fixes:
{string.Join("\n", reviewResult.SuggestedFixes.Select((f, i) => $"{i + 1}. {f}"))}

Milestone notes:
{string.Join("\n", reviewResult.MilestoneNotes.OrderBy(k => k.Key).Select(k => $"  Milestone {k.Key}: {k.Value}"))}

Apply these fixes. Then run run_build to verify.";

            var fixResult = await _agenticExecutor.ExecuteAsync(
                prompt: fixPrompt,
                systemInstruction: WithWorkspaceContext(_artificerPrompt + "\n\nApply the Observer's review feedback precisely. Make targeted edits only.", ToolProfiles.Artificer),
                slotId: ArtificerSlotId,
                maxIterations: 15,
                ct: ct).ConfigureAwait(false);

            var fixBuildResult = fixResult.ToolResults
                .Where(t => t.ToolName == "run_build")
                .Select(t => ParseBuildResultFromToolOutput(t.Result))
                .LastOrDefault(r => r != null);

            if (fixBuildResult == null || !fixBuildResult.Success)
            {
                // Second failure — escape hatch
                blueprint.RequiresHumanIntervention = true;
                blueprint.IdentifiedBlockers.Add(new ActiveBlocker
                {
                    Code = "REVIEW_REJECTED",
                    Description = $"Observer strictly rejected execution (fix retry failed): {reviewResult.Feedback}",
                    Timestamp = DateTime.UtcNow
                });
                await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

                await BroadcastEvent(sessionId, "EscapeHatchActivated", new
                {
                    reason = "Observer review rejected execution and fix retry failed",
                    requiresHumanIntervention = true,
                    feedback = reviewResult.Feedback
                }).ConfigureAwait(false);

                return new ExecutionResult(
                    false,
                    "Observer review rejected execution",
                    blueprint,
                    completedCount,
                    blueprint.Milestones.Count);
            }

            _logger.LogInformation("Observer review fixes applied successfully");
        }

        // Save advisory notes if approved with notes
        if (reviewResult.Approved && reviewResult.SuggestedFixes.Count > 0)
        {
            _logger.LogInformation("Observer approved with advisory notes: {Feedback}", reviewResult.Feedback);
            await BroadcastEvent(sessionId, "AdvisoryNotes", new
            {
                feedback = reviewResult.Feedback,
                suggestedFixes = reviewResult.SuggestedFixes.ToArray(),
                milestoneNotes = reviewResult.MilestoneNotes
            }).ConfigureAwait(false);
        }

        await BroadcastEvent(sessionId, "ExecutionComplete", new
        {
            blueprintId,
            masterObjective = blueprint.MasterObjective,
            completedMilestones = completedCount,
            totalMilestones = blueprint.Milestones.Count
        }).ConfigureAwait(false);

        // Auto-archive on success if configured
        if (_autoArchiveOnSuccess)
        {
            if (_executionArchiver == null)
            {
                _logger.LogWarning("ArtificerHandler: AutoArchiveOnSuccess is true but RAG is disabled — skipping archival for blueprint {BlueprintId}.", blueprintId);
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await BroadcastEvent(sessionId, "ArchivingStarted", new
                        {
                            blueprintId,
                            bookTitle = blueprint.MasterObjective
                        }).ConfigureAwait(false);

                        var archivalResult = await _executionArchiver.ArchiveExecutionAsync(blueprint).ConfigureAwait(false);

                        await BroadcastEvent(sessionId, archivalResult.Success ? "ArchivingComplete" : "ArchivingFailed", new
                        {
                            blueprintId,
                            success = archivalResult.Success,
                            bookTitle = archivalResult.BookTitle,
                            sectionsArchived = archivalResult.SectionsArchived,
                            error = archivalResult.Error
                        }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "ArtificerHandler: auto-archiving failed for blueprint {BlueprintId}", blueprintId);
                        await BroadcastEvent(sessionId, "ArchivingFailed", new
                        {
                            blueprintId,
                            error = ex.Message
                        }).ConfigureAwait(false);
                    }
                }, CancellationToken.None);
            }
        }

        return new ExecutionResult(
            true,
            null,
            blueprint,
            completedCount,
            blueprint.Milestones.Count);
    }

    async Task<ExecutionReviewResult> RunPostExecutionReviewAsync(
        ActiveBlueprintState blueprint,
        string? sessionId,
        CancellationToken ct)
    {
        await BroadcastEvent(sessionId, "ReviewStarted", new
        {
            blueprintId = blueprint.BlueprintId,
            milestoneCount = blueprint.Milestones.Count
        }).ConfigureAwait(false);

        // Run final build
        var buildResult = await RunBuildAsync(ct).ConfigureAwait(false);
        var buildOutput = buildResult != null
            ? (buildResult.Success ? $"Build succeeded in {buildResult.DurationMs}ms" : $"Build failed: {string.Join("\n", buildResult.Errors.Select(e => $"{e.ErrorCode}: {e.Message}"))}")
            : "Build could not be executed";

        // Collect unified diff via git
        var unifiedDiff = await RunGitDiffAsync(blueprint.DirtyFiles, ct).ConfigureAwait(false);

        await BroadcastEvent(sessionId, "ReviewIn progress", new
        {
            blueprintId = blueprint.BlueprintId,
            dirtyFiles = blueprint.DirtyFiles.Count,
            buildOutput
        }).ConfigureAwait(false);

        var reviewResult = await _observerHandler.ReviewFullExecutionAsync(
            blueprint,
            unifiedDiff,
            buildOutput,
            ct).ConfigureAwait(false);

        return reviewResult;
    }

    async Task<BuildResult?> RunBuildAsync(CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = "build /p:UseSharedCompilation=false -clp:ErrorsOnly",
            WorkingDirectory = _workspaceRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Process? process = null;

        try
        {
            process = System.Diagnostics.Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start dotnet build process");

            var tasks = new[]
            {
                process.StandardOutput.ReadToEndAsync(),
                process.StandardError.ReadToEndAsync()
            };

            await Task.WhenAll(tasks);

            bool exited = await Task.Run(() => process.WaitForExit(60000));
            if (!exited)
            {
                process.Kill(true);
                return null;
            }

            stopwatch.Stop();
            return CompilerOutputParser.Parse(tasks[0].Result, tasks[1].Result, (int)stopwatch.ElapsedMilliseconds);
        }
        catch
        {
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    async Task<string> RunGitDiffAsync(IEnumerable<string> dirtyFiles, CancellationToken ct)
    {
        var files = dirtyFiles.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        var arguments = files.Count > 0
            ? $"diff -- {string.Join(" ", files)}"
            : "diff";

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = _workspaceRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        try
        {
            using var process = System.Diagnostics.Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start git process");

            var tasks = new[]
            {
                process.StandardOutput.ReadToEndAsync(),
                process.StandardError.ReadToEndAsync()
            };

            await Task.WhenAll(tasks);
            await Task.Run(() => process.WaitForExit(15000));

            var diff = tasks[0].Result.Trim();
            return string.IsNullOrEmpty(diff) ? "(no changes)" : diff;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ArtificerHandler: git diff failed");
            return $"(git diff failed: {ex.Message})";
        }
    }

    public async Task RollbackMilestoneAsync(
        Guid blueprintId,
        string? sessionId,
        CancellationToken ct = default)
    {
        var blueprint = await LoadBlueprintAsync(blueprintId).ConfigureAwait(false);
        if (blueprint == null) return;

        var activeMilestone = blueprint.Milestones.FirstOrDefault(m => m.Status == MilestoneStatus.Active);
        if (activeMilestone == null)
        {
            _logger.LogWarning("ArtificerHandler: no active milestone to rollback for blueprint {BlueprintId}", blueprintId);
            return;
        }

        _logger.LogInformation("ArtificerHandler: rolling back milestone {Order} for blueprint {BlueprintId}", activeMilestone.Order, blueprintId);

        await _checkpointManager.RevertToCachedStateAsync(blueprintId).ConfigureAwait(false);

        activeMilestone.Status = MilestoneStatus.Pending;
        // Reset all step statuses to pending so the milestone status persists correctly
        foreach (var step in activeMilestone.Steps)
        {
            step.Status = StepStatus.Pending;
        }
        blueprint.EditEntropyCounter = 0;
        blueprint.SameErrorRecursionCount = 0;
        blueprint.LastCompilerErrorMessage = null;
        blueprint.DirtyFiles.Clear();
        await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

        await BroadcastEvent(sessionId, "MilestoneRolledBack", new
        {
            blueprintId,
            milestoneOrder = activeMilestone.Order,
            milestoneDescription = activeMilestone.Description
        }).ConfigureAwait(false);
    }

    public async Task RedoMilestoneAsync(
        Guid blueprintId,
        string? sessionId,
        CancellationToken ct = default)
    {
        var blueprint = await LoadBlueprintAsync(blueprintId).ConfigureAwait(false);
        if (blueprint == null) return;

        _logger.LogInformation("ArtificerHandler: redoing last rolled-back milestone for blueprint {BlueprintId}", blueprintId);

        await _checkpointManager.RedoLastDeltaAsync(blueprintId).ConfigureAwait(false);

        // Mark the first pending milestone as active again
        var pendingMilestone = blueprint.Milestones.FirstOrDefault(m => m.Status == MilestoneStatus.Pending);
        if (pendingMilestone != null)
        {
            pendingMilestone.Status = MilestoneStatus.Active;
            // Also mark first pending step as active so the status persists to TODO.md
            var firstPendingStep = pendingMilestone.Steps.FirstOrDefault(s => s.Status == StepStatus.Pending);
            if (firstPendingStep != null)
            {
                firstPendingStep.Status = StepStatus.Active;
            }
        }

        await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

        await BroadcastEvent(sessionId, "MilestoneRedone", new
        {
            blueprintId,
            milestoneOrder = pendingMilestone?.Order,
            milestoneDescription = pendingMilestone?.Description
        }).ConfigureAwait(false);
    }

    // --- Private helpers ---

    async Task<bool> ExecuteStepAsync(
        ActiveBlueprintState blueprint,
        StateMilestone milestone,
        TechnicalStep step,
        string? sessionId,
        CancellationToken ct)
    {
        step.Status = StepStatus.Active;
        await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

        await BroadcastEvent(sessionId, "StepStarted", new
        {
            blueprintId = blueprint.BlueprintId,
            milestoneOrder = milestone.Order,
            stepOrder = step.StepOrder,
            stepDescription = step.Description,
            targetFiles = step.TargetFilePaths.ToArray()
        }).ConfigureAwait(false);

        // Build execution prompt
        var focusChainXml = (await _focusChainEngine.BuildFocusChainXmlAsync(ct).ConfigureAwait(false)) ?? string.Empty;

        var stepPrompt = $@"Execute this technical step:

Step: {step.Description}
Target Files: {string.Join(", ", step.TargetFilePaths)}
Verification: {step.VerificationConstraint}

{focusChainXml}

Instructions:
1. Read the target files first to understand current state.
2. Make the required edits using edit_file or write_file tools.
3. After editing, run run_build to verify compilation.
4. If build fails, analyze the errors and fix them.
5. Continue until the build succeeds or you determine the step cannot be completed.

Output ONLY a JSON result:
{{""success"": true, ""notes"": ""what was done""}}
or
{{""success"": false, ""notes"": ""why it failed""}}";

        // Run agentic loop on Slot 1
        var agenticResult = await _agenticExecutor.ExecuteAsync(
            prompt: stepPrompt,
            systemInstruction: WithWorkspaceContext(_artificerPrompt, ToolProfiles.Artificer),
            slotId: ArtificerSlotId,
            maxIterations: 50,
            ct: ct).ConfigureAwait(false);

        // Track dirty files and overlapping edits from tool results
        var modifiedRegions = new List<EditRegion>();

        foreach (var toolResult in agenticResult.ToolResults)
        {
            if (toolResult.ToolName == "edit_file")
            {
                try
                {
                    var unwrapped = UnwrapToolResult(toolResult.Result);
                    if (unwrapped != null)
                    {
                        var resultObj = unwrapped.Value;
                        if (resultObj.TryGetProperty("path", out var pathProp) &&
                            resultObj.TryGetProperty("startLine", out var startProp) &&
                            resultObj.TryGetProperty("endLine", out var endProp))
                        {
                            var filePath = pathProp.GetString();
                            int start = startProp.GetInt32();
                            int end = endProp.GetInt32();

                            if (!string.IsNullOrEmpty(filePath))
                            {
                                blueprint.DirtyFiles.Add(filePath);
                                blueprint.LastModifiedFilePath = filePath;

                                bool isOverlap = modifiedRegions.Any(r =>
                                    r.FilePath == filePath &&
                                    Math.Max(r.StartLine, start) <= Math.Min(r.EndLine, end));

                                if (isOverlap)
                                {
                                    blueprint.EditEntropyCounter++;
                                    _logger.LogInformation("ArtificerHandler: overlapping edit detected in {File} on lines {Start}-{End}. Entropy count: {Count}",
                                        Path.GetFileName(filePath), start, end, blueprint.EditEntropyCounter);
                                }

                                modifiedRegions.Add(new EditRegion(filePath, start, end));

                                _checkpointManager.TrackFileLifecycle(
                                    filePath,
                                    FileOperation.Modified,
                                    null);
                            }
                        }
                    }
                    else
                    {
                        // Fallback: parse arguments for path tracking only, skip entropy
                        using var doc = JsonDocument.Parse(toolResult.Arguments);
                        if (doc.RootElement.TryGetProperty("path", out var fallbackPath))
                        {
                            var fp = fallbackPath.GetString();
                            if (!string.IsNullOrEmpty(fp))
                            {
                                blueprint.DirtyFiles.Add(fp);
                                blueprint.LastModifiedFilePath = fp;
                            }
                        }
                    }
                }
                catch
                {
                    // Best effort tracking
                }
            }
            else if (toolResult.ToolName == "write_file")
            {
                try
                {
                    var unwrapped = UnwrapToolResult(toolResult.Result);
                    if (unwrapped != null && unwrapped.Value.TryGetProperty("path", out var wp))
                    {
                        var filePath = wp.GetString();
                        if (!string.IsNullOrEmpty(filePath))
                        {
                            blueprint.DirtyFiles.Add(filePath);
                            blueprint.LastModifiedFilePath = filePath;

                            _checkpointManager.TrackFileLifecycle(
                                filePath,
                                FileOperation.Modified,
                                null);
                        }
                    }
                }
                catch
                {
                    // Best effort tracking
                }
            }
        }

        // HARD HALT: Check edit entropy after agentic loop
        if (blueprint.EditEntropyCounter > MaxEditEntropy)
        {
            await BroadcastEvent(sessionId, "SafetyHalt", new
            {
                reason = $"Edit entropy threshold reached: {blueprint.EditEntropyCounter} overlapping edit(s)",
                requiresHumanIntervention = false
            }).ConfigureAwait(false);

            _logger.LogWarning("ArtificerHandler: edit entropy hard halt ({Count} overlapping edit(s)). Evaluating build state.", blueprint.EditEntropyCounter);

            // Route to Observer for analysis
            var lastBuildForEntropy = agenticResult.ToolResults
                .Where(t => t.ToolName == "run_build")
                .Select(t => ParseBuildResultFromToolOutput(t.Result))
                .LastOrDefault(r => r != null);

            if (lastBuildForEntropy != null && lastBuildForEntropy.Errors.Count > 0)
            {
                var observerAnalysis = await _observerHandler.AnalyzeErrorsAsync(
                    blueprint, lastBuildForEntropy.Errors, ct).ConfigureAwait(false);

                await BroadcastEvent(sessionId, "ErrorAnalyzed", new
                {
                    classification = observerAnalysis.Classification.ToString(),
                    strategy = observerAnalysis.SuggestedStrategy,
                    confidence = observerAnalysis.Confidence,
                    escalatedToLLM = observerAnalysis.EscalatedToLLM
                }).ConfigureAwait(false);

                // Retry with Observer's strategy
                var observerRetryPrompt = $@"Previous edits caused high edit entropy ({blueprint.EditEntropyCounter} overlapping edit(s)).
The Observer analyzed the errors and suggests this strategy:

{observerAnalysis.SuggestedStrategy}

Affected files: {string.Join(", ", observerAnalysis.AffectedFiles)}

Apply this strategy carefully. Make minimal, targeted edits. Then run run_build to verify.";

                var observerRetryResult = await _agenticExecutor.ExecuteAsync(
                    prompt: observerRetryPrompt,
                    systemInstruction: WithWorkspaceContext(_artificerPrompt + "\n\nApply the Observer's strategy precisely. Make minimal edits.", ToolProfiles.Artificer),
                    slotId: ArtificerSlotId,
                    maxIterations: 10,
                    ct: ct).ConfigureAwait(false);

                var observerRetryBuild = observerRetryResult.ToolResults
                    .Where(t => t.ToolName == "run_build")
                    .Select(t => ParseBuildResultFromToolOutput(t.Result))
                    .LastOrDefault(r => r != null);

                if (observerRetryBuild != null && observerRetryBuild.Success)
                {
                    await BroadcastEvent(sessionId, "ObserverCorrectionApplied", new
                    {
                        blueprintId = blueprint.BlueprintId,
                        milestoneOrder = milestone.Order,
                        stepOrder = step.StepOrder
                    }).ConfigureAwait(false);

                    blueprint.EditEntropyCounter = 0;
                    blueprint.SameErrorRecursionCount = 0;
                    blueprint.LastCompilerErrorMessage = null;
                    blueprint.DirtyFiles.Clear();
                    step.Status = StepStatus.Completed;
                    await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

                    await BroadcastEvent(sessionId, "StepCompleted", new
                    {
                        blueprintId = blueprint.BlueprintId,
                        milestoneOrder = milestone.Order,
                        stepOrder = step.StepOrder
                    }).ConfigureAwait(false);

                    return true;
                }

                // Observer retry failed — mark step as failed
                step.Status = StepStatus.Failed;
                await WriteBlueprintAsync(blueprint).ConfigureAwait(false);
                return false;
            }
            else if (lastBuildForEntropy != null && lastBuildForEntropy.Success)
            {
                // Build succeeded — entropy halt was a false positive
                _logger.LogInformation("ArtificerHandler: edit entropy halt but build succeeded ({DurationMs}ms). Resetting counters and completing step.",
                    lastBuildForEntropy.DurationMs);

                blueprint.EditEntropyCounter = 0;
                blueprint.SameErrorRecursionCount = 0;
                blueprint.LastCompilerErrorMessage = null;
                blueprint.DirtyFiles.Clear();
                step.Status = StepStatus.Completed;
                await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

                await BroadcastEvent(sessionId, "StepCompleted", new
                {
                    blueprintId = blueprint.BlueprintId,
                    milestoneOrder = milestone.Order,
                    stepOrder = step.StepOrder
                }).ConfigureAwait(false);

                return true;
            }
            else
            {
                // No build result at all — mark step as failed
                _logger.LogWarning("ArtificerHandler: edit entropy halt with no build result. Marking step as failed.");
                step.Status = StepStatus.Failed;
                await WriteBlueprintAsync(blueprint).ConfigureAwait(false);
                return false;
            }
        }

        // Parse build results from tool results to check for success
        var lastBuildResult = agenticResult.ToolResults
            .Where(t => t.ToolName == "run_build")
            .Select(t => ParseBuildResultFromToolOutput(t.Result))
            .LastOrDefault(r => r != null);

        if (lastBuildResult != null && !lastBuildResult.Success)
        {
            // Build failed - analyze errors
            var errors = lastBuildResult.Errors;
            var errorText = errors.Count > 0
                ? string.Join("\n", errors.Select(e => $"{e.ErrorCode}: {e.Message}"))
                : "Build failed";

            // Check error recursion
            string? currentErrorSignature = ExtractErrorSignature(errorText);
            string? lastErrorSignature = blueprint.LastCompilerErrorMessage != null
                ? ExtractErrorSignature(blueprint.LastCompilerErrorMessage)
                : null;

            if (currentErrorSignature != null && currentErrorSignature == lastErrorSignature)
            {
                blueprint.SameErrorRecursionCount++;
            }
            else
            {
                blueprint.SameErrorRecursionCount = 1;
                blueprint.LastCompilerErrorMessage = errorText;
            }

            await BroadcastEvent(sessionId, "BuildFailed", new
            {
                blueprintId = blueprint.BlueprintId,
                milestoneOrder = milestone.Order,
                stepOrder = step.StepOrder,
                errors = errors.Select(e => new
                {
                    e.FilePath,
                    e.Line,
                    e.Column,
                    e.ErrorCode,
                    e.Message
                }),
                errorRecursionCount = blueprint.SameErrorRecursionCount
            }).ConfigureAwait(false);

            if (blueprint.SameErrorRecursionCount >= MaxErrorRecursion)
            {
                // Route to Observer for analysis before deciding next action
                var observerAnalysis = await _observerHandler.AnalyzeErrorsAsync(
                    blueprint, errors, ct).ConfigureAwait(false);

                await BroadcastEvent(sessionId, "ErrorAnalyzed", new
                {
                    classification = observerAnalysis.Classification.ToString(),
                    strategy = observerAnalysis.SuggestedStrategy,
                    confidence = observerAnalysis.Confidence,
                    escalatedToLLM = observerAnalysis.EscalatedToLLM
                }).ConfigureAwait(false);

                // Observer-guided retry
                var observerRetryPrompt = $@"Build has failed with the same error {blueprint.SameErrorRecursionCount} times.
The Observer analyzed the errors and suggests:

{observerAnalysis.SuggestedStrategy}

Classification: {observerAnalysis.Classification}
      {(observerAnalysis.LLMNotes != null ? $"LLM Notes: {observerAnalysis.LLMNotes}" : "")}

Apply this strategy. Make structural changes if needed. Then run run_build to verify.";

                var observerRetryResult = await _agenticExecutor.ExecuteAsync(
                    prompt: observerRetryPrompt,
                    systemInstruction: WithWorkspaceContext(_artificerPrompt + "\n\nApply the Observer's structural analysis. Make the necessary changes.", ToolProfiles.Artificer),
                    slotId: ArtificerSlotId,
                    maxIterations: 15,
                    ct: ct).ConfigureAwait(false);

                var observerRetryBuild = observerRetryResult.ToolResults
                    .Where(t => t.ToolName == "run_build")
                    .Select(t => ParseBuildResultFromToolOutput(t.Result))
                    .LastOrDefault(r => r != null);

                if (observerRetryBuild != null && observerRetryBuild.Success)
                {
                    await BroadcastEvent(sessionId, "ObserverCorrectionApplied", new
                    {
                        blueprintId = blueprint.BlueprintId,
                        milestoneOrder = milestone.Order,
                        stepOrder = step.StepOrder
                    }).ConfigureAwait(false);

                    blueprint.SameErrorRecursionCount = 0;
                    blueprint.LastCompilerErrorMessage = null;
                    blueprint.EditEntropyCounter = 0;
                    blueprint.DirtyFiles.Clear();
                    step.Status = StepStatus.Completed;
                    await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

                    await BroadcastEvent(sessionId, "StepCompleted", new
                    {
                        blueprintId = blueprint.BlueprintId,
                        milestoneOrder = milestone.Order,
                        stepOrder = step.StepOrder
                    }).ConfigureAwait(false);

                    return true;
                }

                // Observer retry failed — secondary failure, trigger escape hatch
                blueprint.RequiresHumanIntervention = true;
                blueprint.IdentifiedBlockers.Add(new ActiveBlocker
                {
                    Code = "ERROR_RECURSION",
                    Description = $"Same compilation error repeated {blueprint.SameErrorRecursionCount} times. Observer correction failed. {currentErrorSignature}",
                    Timestamp = DateTime.UtcNow
                });

                await BroadcastEvent(sessionId, "EscapeHatchActivated", new
                {
                    reason = $"Error recursion exceeded after Observer correction: {blueprint.SameErrorRecursionCount} occurrences",
                    requiresHumanIntervention = true,
                    error = currentErrorSignature,
                    observerStrategy = observerAnalysis.SuggestedStrategy
                }).ConfigureAwait(false);

                step.Status = StepStatus.Failed;
                await WriteBlueprintAsync(blueprint).ConfigureAwait(false);
                return false;
            }

            // Normal retry: feed errors back to LLM
            var retryPrompt = $@"The build failed with these errors:
{errorText}

Error recursion count: {blueprint.SameErrorRecursionCount}

Analyze the errors and fix them. Then run run_build again to verify.";

            var retryResult = await _agenticExecutor.ExecuteAsync(
                prompt: retryPrompt,
                systemInstruction: WithWorkspaceContext(_artificerPrompt + "\n\nFix the compilation errors and rebuild.", ToolProfiles.Artificer),
                slotId: ArtificerSlotId,
                maxIterations: 10,
                ct: ct).ConfigureAwait(false);

            // Check the retry build result
            var retryBuildResult = retryResult.ToolResults
                .Where(t => t.ToolName == "run_build")
                .Select(t => ParseBuildResultFromToolOutput(t.Result))
                .LastOrDefault(r => r != null);

            if (retryBuildResult == null || !retryBuildResult.Success)
            {
                // Retry failed - rollback step
                await BroadcastEvent(sessionId, "StepRolledBack", new
                {
                    blueprintId = blueprint.BlueprintId,
                    milestoneOrder = milestone.Order,
                    stepOrder = step.StepOrder,
                    reason = "Build failed after retry"
                }).ConfigureAwait(false);

                step.Status = StepStatus.Failed;
                await WriteBlueprintAsync(blueprint).ConfigureAwait(false);
                return false;
            }

            // Retry succeeded
            blueprint.SameErrorRecursionCount = 0;
            blueprint.LastCompilerErrorMessage = null;
            blueprint.DirtyFiles.Clear();
        }
        else if (lastBuildResult != null && lastBuildResult.Success)
        {
            await BroadcastEvent(sessionId, "BuildSucceeded", new
            {
                blueprintId = blueprint.BlueprintId,
                milestoneOrder = milestone.Order,
                stepOrder = step.StepOrder,
                durationMs = lastBuildResult.DurationMs
            }).ConfigureAwait(false);

            blueprint.EditEntropyCounter = 0;
            blueprint.SameErrorRecursionCount = 0;
            blueprint.LastCompilerErrorMessage = null;
            blueprint.DirtyFiles.Clear();
        }

        step.Status = StepStatus.Completed;
        await WriteBlueprintAsync(blueprint).ConfigureAwait(false);

        await BroadcastEvent(sessionId, "StepCompleted", new
        {
            blueprintId = blueprint.BlueprintId,
            milestoneOrder = milestone.Order,
            stepOrder = step.StepOrder
        }).ConfigureAwait(false);

        return true;
    }

    static string LoadArtificerPrompt(string workspaceRoot)
    {
        try
        {
            var path = Path.Combine(workspaceRoot, "Prompts", "ArtificerBuild.md");
            if (File.Exists(path))
                return File.ReadAllText(path).Trim();
        }
        catch
        {
            // Non-fatal: fall back to default prompt
        }
        return "You are the Artificer. Your job is to execute code changes precisely. Read files, make edits, and verify compilation. Use run_build to check your work.";
    }

    /// <summary>
    /// Unwraps a ToolResponse JSON, extracting the inner "result" object if present.
    /// Returns null if the JSON is invalid or the result is null/missing.
    /// </summary>
    static JsonElement? UnwrapToolResult(string? resultJson)
    {
        if (string.IsNullOrWhiteSpace(resultJson)) return null;

        try
        {
            using var doc = JsonDocument.Parse(resultJson);
            var root = doc.RootElement;

            // ToolResponse wraps as { "result": { ... }, "error": null }
            if (root.TryGetProperty("result", out var rp))
            {
                if (rp.ValueKind == JsonValueKind.Null || rp.ValueKind == JsonValueKind.Undefined) return null;
                if (rp.ValueKind == JsonValueKind.Object) return rp.Clone();
            }

            // No "result" property or not an object — return root if it's an object
            if (root.ValueKind == JsonValueKind.Object) return root.Clone();
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Strips file path, line number, and column from a compiler error to get the core signature.
    /// Prevents position changes from bypassing the recursion lock.
    /// </summary>
    static string? ExtractErrorSignature(string? errorText)
    {
        if (string.IsNullOrWhiteSpace(errorText)) return null;

        // Take the first error line and extract just the error code and message
        var firstLine = errorText.Split('\n')[0].Trim();

        // Match pattern like "CS0168: The variable 'x' is declared but never used"
        var match = Regex.Match(firstLine, @"(CS\d+):\s*(.+)");
        if (match.Success)
        {
            return $"{match.Groups[1].Value}:{match.Groups[2].Value.Trim()}";
        }

        // Fallback: return the whole first line
        return firstLine;
    }

    BuildResult? ParseBuildResultFromToolOutput(string? resultJson)
    {
        if (string.IsNullOrWhiteSpace(resultJson)) return null;

        try
        {
            using var doc = JsonDocument.Parse(resultJson);
            var root = doc.RootElement;

            // The MCP tool returns { "result": { "success": ..., "errors": ..., ... } }
            // or directly { "success": ..., "errors": ..., ... }
            var resultElement = root.TryGetProperty("result", out var rp) && rp.ValueKind == JsonValueKind.Object ? rp : root;

            bool success = resultElement.TryGetProperty("success", out var sp) && sp.GetBoolean();
            int durationMs = resultElement.TryGetProperty("duration_ms", out var dp) ? dp.GetInt32() : 0;

            var errors = new List<CompilerError>();
            if (resultElement.TryGetProperty("errors", out var ep) && ep.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in ep.EnumerateArray())
                {
                    var fp = e.TryGetProperty("file_path", out var f) ? f.GetString() ?? string.Empty : string.Empty;
                    int line = e.TryGetProperty("line", out var l) ? l.GetInt32() : 0;
                    int col = e.TryGetProperty("column", out var c) ? c.GetInt32() : 0;
                    var code = e.TryGetProperty("error_code", out var co) ? co.GetString() ?? string.Empty : string.Empty;
                    var msg = e.TryGetProperty("message", out var m) ? m.GetString() ?? string.Empty : string.Empty;
                    var sev = e.TryGetProperty("severity", out var s) ? s.GetString() ?? "error" : "error";
                    errors.Add(new CompilerError(fp, line, col, code, msg, sev));
                }
            }

            return new BuildResult(success, errors, new List<CompilerError>(), durationMs, null);
        }
        catch
        {
            return null;
        }
    }

    async Task BroadcastEvent(string? sessionId, string eventName, object payload)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            try
            {
                await _hub.Clients.Group(sessionId).SendAsync(eventName, payload).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "ArtificerHandler: failed to broadcast {EventName}", eventName);
            }
        }
    }

    async Task<ActiveBlueprintState?> LoadBlueprintAsync(Guid blueprintId)
    {
        try
        {
            if (!_planManager.HasActivePlan())
                return null;

            var metadata = await _planManager.ReadMetadataAsync().ConfigureAwait(false);
            if (metadata?.BlueprintId != blueprintId)
            {
                _logger.LogWarning("ArtificerHandler: blueprint ID mismatch. Expected {Expected}, got {Actual}",
                    blueprintId, metadata?.BlueprintId);
                return null;
            }

            var milestones = await _planManager.ReadPlanAsync().ConfigureAwait(false);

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
        catch (Exception ex)
        {
            _logger.LogError(ex, "ArtificerHandler: failed to load blueprint {BlueprintId}", blueprintId);
            return null;
        }
    }

    async Task WriteBlueprintAsync(ActiveBlueprintState blueprint)
    {
        try
        {
            // Write milestones to TODO.md
            await _planManager.WritePlanAsync(blueprint.Milestones).ConfigureAwait(false);

            // Update metadata
            var metadata = await _planManager.ReadMetadataAsync().ConfigureAwait(false);
            if (metadata != null)
            {
                metadata.BlueprintId = blueprint.BlueprintId;
                metadata.MasterObjective = blueprint.MasterObjective;
                metadata.TargetProject = blueprint.TargetProject;
                metadata.IsGrounded = blueprint.IsGrounded;
                metadata.EditEntropyCounter = blueprint.EditEntropyCounter;
                metadata.SameErrorRecursionCount = blueprint.SameErrorRecursionCount;
                metadata.LastCompilerErrorMessage = blueprint.LastCompilerErrorMessage;
                metadata.RequiresHumanIntervention = blueprint.RequiresHumanIntervention;
                metadata.DirtyFiles = blueprint.DirtyFiles;
                metadata.LastModifiedFilePath = blueprint.LastModifiedFilePath;
                metadata.IdentifiedBlockers = blueprint.IdentifiedBlockers;
                await _planManager.WriteMetadataAsync(metadata).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ArtificerHandler: failed to write blueprint state");
        }
    }
}
