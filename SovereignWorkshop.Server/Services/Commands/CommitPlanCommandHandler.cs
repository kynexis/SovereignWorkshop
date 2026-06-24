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

    public string Name => "/commit-plan";
    public string Description => "Ground the draft plan with the Observer and produce an executable blueprint.";

    public CommitPlanCommandHandler(
        ISlotStateManager slotStateManager,
        IObserverHandler observerHandler,
        IQuestionService questionService,
        IHubContext<ChatHub> chatHub,
        IHubContext<TerminalHub> terminalHub,
        ILogger<CommitPlanCommandHandler> logger)
    {
        _slotStateManager = slotStateManager;
        _observerHandler = observerHandler;
        _questionService = questionService;
        _chatHub = chatHub;
        _terminalHub = terminalHub;
        _logger = logger;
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
