using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Server.Hubs;
using SovereignWorkshop.Server.Services.Agentic;

namespace SovereignWorkshop.Server.Services.Commands;

public class CommitPlanCommandHandler : ICommandHandler
{
    private readonly ISlotStateManager _slotStateManager;
    private readonly IObserverHandler _observerHandler;
    private readonly IQuestionService _questionService;
    private readonly IHubContext<ChatHub> _chatHub;
    private readonly IHubContext<TerminalHub> _terminalHub;
    private readonly ILogger<CommitPlanCommandHandler> _logger;
    private readonly MarkdownPlanManager _planManager;

    public string Name => "/commit-plan";
    public string Description => "Ground the draft plan with the Observer and produce an executable blueprint.";

    public CommitPlanCommandHandler(
        ISlotStateManager slotStateManager,
        IObserverHandler observerHandler,
        IQuestionService questionService,
        IHubContext<ChatHub> chatHub,
        IHubContext<TerminalHub> terminalHub,
        ILogger<CommitPlanCommandHandler> logger,
        MarkdownPlanManager planManager)
    {
        _slotStateManager = slotStateManager;
        _observerHandler = observerHandler;
        _questionService = questionService;
        _chatHub = chatHub;
        _terminalHub = terminalHub;
        _logger = logger;
        _planManager = planManager;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var draftPath = Path.Combine(Directory.GetCurrentDirectory(), "active_plan_draft.md");
        if (!File.Exists(draftPath))
        {
            return new CommandResult(false, "No draft plan found. Run /draft-plan first.", null, null);
        }

        var draftMarkdown = await File.ReadAllTextAsync(draftPath, ct).ConfigureAwait(false);

        // Save Strategist KV cache state, then erase Slot 0 for Observer handoff
        string? strategistSaveError = null;
        try
        {
            await _slotStateManager.SaveSlotStateAsync(0, $"strategist_pre_commit_{DateTime.UtcNow:yyyyMMddHHmmss}.bin", ct).ConfigureAwait(false);
            await _slotStateManager.ResetSlotAsync(0, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save Strategist slot state for commit-plan");
            strategistSaveError = ex.Message;
        }

        if (!string.IsNullOrEmpty(strategistSaveError))
        {
            _logger.LogWarning("Failed to save Strategist state: {Error}. Proceeding without state preservation.", strategistSaveError);
        }

        var targetSessionId = context.SessionId;
        var connectionId = context.ConnectionId;
        _logger.LogInformation("Starting commit-plan finalization for session {SessionId}", targetSessionId);

        var builtInTools = new Dictionary<string, Func<string, CancellationToken, Task<string>>>
        {
            ["ask_question"] = async (argsJson, _) =>
            {
                var question = AgenticExecutor.ExtractQuestionFromArgs(argsJson);
                _logger.LogInformation("Observer question for session {SessionId}: {Question}", targetSessionId, question);
                // Send question text directly to terminal + switch prompt to Observer mode
                await _terminalHub.Clients.Client(connectionId).SendAsync("terminalWrite",
                    $"\n\x1b[33m[Observer]\x1b[0m {question}\n\x1b[33m[Observer] > \x1b[0m").ConfigureAwait(false);
                await _terminalHub.Clients.Client(connectionId).SendAsync("promptChanged",
                    "\x1b[33m[Observer] > \x1b[0m").ConfigureAwait(false);
                // Trigger notification pulse for the terminal panel
                await _terminalHub.Clients.Client(connectionId).SendAsync("notification",
                    $"Observer: {question}").ConfigureAwait(false);

                _logger.LogInformation("Waiting for user answer for connection {Conn}", connectionId);
                var answer = await _questionService.AskQuestionAsync(connectionId, question, ct).ConfigureAwait(false);
                _logger.LogInformation("Received answer for connection {Conn}: {Answer}", connectionId, answer);
                return System.Text.Json.JsonSerializer.Serialize(new { answer });
            },
            ["explore_codebase"] = async (argsJson, toolCt) =>
            {
                var query = AgenticExecutor.ExtractExploreQueryFromArgs(argsJson);
                var exploreResult = await _observerHandler.ExploreCodebaseAsync(query, toolCt).ConfigureAwait(false);
                _logger.LogInformation("explore_codebase returned findings (length {Len})", exploreResult.Findings?.Length ?? 0);
                return exploreResult.Findings;
            },
            ["update_todo"] = async (args, token) =>
            {
                string markdownContent = "";
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(args);
                    if (doc.RootElement.TryGetProperty("content", out var contentProp))
                    {
                        markdownContent = contentProp.GetString() ?? "";
                    }
                    else if (doc.RootElement.TryGetProperty("markdown", out var mdProp))
                    {
                        markdownContent = mdProp.GetString() ?? "";
                    }
                    else
                    {
                        markdownContent = args.Trim('"');
                    }
                }
                catch
                {
                    markdownContent = args.Trim('"');
                }

                if (string.IsNullOrWhiteSpace(markdownContent))
                {
                    return "Error: markdown content is empty.";
                }

                // Write TODO.md
                await File.WriteAllTextAsync(_planManager.TodoPath, markdownContent, token).ConfigureAwait(false);

                // Parse to validate
                var parsed = MarkdownPlanParser.ParsePlan(markdownContent);
                if (parsed.Count == 0)
                {
                    return "Error: failed to parse any milestones from markdown. Ensure format matches: ## Milestone N: description, followed by - [ ] steps.";
                }

                // Extract master objective and target project from markdown
                var lines = markdownContent.Split('\n');
                var masterObjective = lines.FirstOrDefault(l => l.StartsWith("# ") && !l.StartsWith("## "))?.Replace("# ", "").Trim() ?? "No objective";
                var targetProject = lines.FirstOrDefault(l => l.StartsWith("Target Project:"))?.Replace("Target Project:", "").Trim() ?? "";

                // Create initial metadata
                var metadata = new ExecutionMetadata
                {
                    BlueprintId = Guid.NewGuid(),
                    MasterObjective = masterObjective,
                    TargetProject = targetProject,
                    IsGrounded = true
                };
                await _planManager.WriteMetadataAsync(metadata, token).ConfigureAwait(false);

                _logger.LogInformation("update_todo called. {MilestoneCount} milestones, {StepCount} steps. Blueprint {BlueprintId}.",
                    parsed.Count, parsed.Sum(m => m.Steps.Count), metadata.BlueprintId);

                return $"TODO.md updated successfully. {parsed.Count} milestones, {parsed.Sum(m => m.Steps.Count)} steps. Blueprint ID: {metadata.BlueprintId}";
            }
        };

        // Fire async finalization in background
        _ = Task.Run(async () =>
        {
            try
            {
                _logger.LogInformation("FinalizePlanAsync started for session {SessionId}", targetSessionId);
                var finalizeResult = await _observerHandler.FinalizePlanAsync(
                    draftMarkdown,
                    builtInTools,
                    ct).ConfigureAwait(false);

                if (finalizeResult.Success)
                {
                    var bp = finalizeResult.Blueprint!;
                    _logger.LogInformation("commit-plan succeeded for session {SessionId}. Blueprint {BlueprintId}, {MilestoneCount} milestones, {StepCount} steps.",
                        targetSessionId, bp.BlueprintId, bp.Milestones.Count, bp.Milestones.Sum(m => m.Steps.Count));
                    await _chatHub.Clients.Group(targetSessionId).SendAsync("CommitPlanComplete", new
                    {
                        blueprintId = bp.BlueprintId,
                        masterObjective = bp.MasterObjective,
                        isGrounded = bp.IsGrounded,
                        milestoneCount = bp.Milestones.Count,
                        stepCount = bp.Milestones.Sum(m => m.Steps.Count)
                    }).ConfigureAwait(false);
                }
                else
                {
                    _logger.LogWarning("commit-plan failed for session {SessionId}: {Error}", targetSessionId, finalizeResult.Error);
                    await _chatHub.Clients.Group(targetSessionId).SendAsync("CommitPlanError", new
                    {
                        error = finalizeResult.Error
                    }).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "commit-plan finalization exception for session {SessionId}", targetSessionId);
                await _chatHub.Clients.Group(targetSessionId).SendAsync("CommitPlanError", new
                {
                    error = ex.Message
                }).ConfigureAwait(false);
            }
        }, ct);

        return new CommandResult(
            true,
            null,
            "Plan finalization started. Observer will ground the plan and may ask questions. Progress will be streamed.",
            null);
    }
}
